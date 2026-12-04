import { resetLanguageSource, setLanguageSource } from "@enterpriseforms/i18n";
import { act, render, renderHook, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, describe, expect, it } from "vitest";
import { FormLanguageSelector, useFormDisplayLanguage } from "./FormLanguageSelector";
import { FormRenderer } from "./FormRenderer";
import { canonicalDraft, formLayoutSchema, parseLayout, serializeLayout, translationTextProblem, type FormLayout } from "./layout";
import { sha256Hex, sourceDigest } from "./sha256";
import { createFormText, defaultFormDisplayLanguage, fallbackChain, offeredFormLanguages, pickText, resolveFormDisplayLanguage, translatableTexts } from "./translations";
import { validateValues, type RendererField } from "./validation";

/**
 * Phase C14 renderer (L-PG036): layout v3 reading/writing, the §4F per-text fallback chain, lang/dir marking, RTL, the form
 * display language selector offered from the projection only, and option labels from snapshot translations.
 */

const NAME = "0199a2b3-c4d5-7e6f-8123-456789abc001";
const STATUS = "0199a2b3-c4d5-7e6f-8123-456789abc002";
const SECRET = "0199a2b3-c4d5-7e6f-8123-456789abc003";
const ACTIVE = "0199a2b3-c4d5-7e6f-8123-456789abc011";
const CLOSED = "0199a2b3-c4d5-7e6f-8123-456789abc012";

const fields: RendererField[] = [
  { fieldDefinitionId: NAME, fieldKey: "given_name", fieldDisplayName: "Given name (catalog)", fieldDataType: "String", options: [] },
  {
    fieldDefinitionId: STATUS,
    fieldKey: "status",
    fieldDisplayName: "Status",
    fieldDataType: "Option",
    options: [
      { fieldOptionId: ACTIVE, optionKey: "active", optionDisplayText: "Active", optionSortOrder: 1, isActive: true },
      { fieldOptionId: CLOSED, optionKey: "closed", optionDisplayText: "Closed", optionSortOrder: 2, isActive: true },
    ],
  },
];

function v3(overrides: Partial<FormLayout> = {}): FormLayout {
  return {
    layoutSchemaVersion: 3,
    sourceLanguage: "es",
    title: "Admisión",
    titleTranslations: { en: { text: "Intake" } },
    sections: [
      {
        sectionKey: "main",
        title: "Persona",
        gridColumns: 4,
        translations: { en: { title: { text: "Person" } }, fr: { title: { text: "Personne" } } },
        elements: [
          { kind: "field", fieldDefinitionId: NAME, control: "text", label: "Nombre", helpText: "Como en el documento", required: true, layout: { columnSpan: 2, startOnNewRow: false }, translations: { en: { label: { text: "Given name" }, helpText: { text: "As on the document" } }, ar: { label: { text: "الاسم" } } } },
          {
            kind: "field",
            fieldDefinitionId: STATUS,
            control: "select",
            label: "Estado",
            required: false,
            layout: { columnSpan: 2, startOnNewRow: false },
            options: [
              { fieldOptionId: ACTIVE, optionKey: "active", label: "Activo", sortOrder: 1, isActive: true, translations: { fr: { text: "Actif" }, ar: { text: "نشط" } } },
              { fieldOptionId: CLOSED, optionKey: "closed", label: "Cerrado", sortOrder: 2, isActive: true, translations: { en: { text: "Closed" } } },
            ],
            translations: { fr: { label: { text: "Statut" } } },
          },
          { kind: "field", fieldDefinitionId: SECRET, control: "text", label: "Secreto", required: false, layout: { columnSpan: 4, startOnNewRow: true }, translations: { de: { label: { text: "Geheimnis" } } } },
        ],
      },
    ],
    ...overrides,
  };
}

afterEach(() => resetLanguageSource());

const preference = (language: string) => setLanguageSource({ getLanguage: () => language, subscribe: () => () => undefined });

describe("layout schema v3", () => {
  it("reads a v3 layout with translations and keeps v1/v2 layouts readable", () => {
    const parsed = parseLayout(JSON.stringify(v3()));
    expect(parsed.sourceLanguage).toBe("es");
    expect(parsed.sections[0]!.elements[1]).toMatchObject({ options: [{ translations: { fr: { text: "Actif" } } }, { translations: { en: { text: "Closed" } } }] });
    expect(formLayoutSchema.safeParse({ layoutSchemaVersion: 1, title: "t", sections: [{ sectionKey: "m", elements: [] }] }).success).toBe(true);
    expect(formLayoutSchema.safeParse({ layoutSchemaVersion: 2, title: "t", sections: [{ sectionKey: "m", elements: [] }] }).success).toBe(true);
  });

  it("refuses translations before v3, in the source language, in an unknown language, empty, with markup or bidirectional controls; accepts ZWJ/ZWNJ", () => {
    const ok = (layout: unknown) => formLayoutSchema.safeParse(layout).success;
    expect(ok({ ...v3(), layoutSchemaVersion: 2 })).toBe(false);
    expect(ok({ layoutSchemaVersion: 2, sourceLanguage: "en", title: "t", sections: [{ sectionKey: "m", elements: [] }] })).toBe(false);
    expect(ok(v3({ titleTranslations: { es: { text: "Igual" } } }))).toBe(false);
    expect(ok(v3({ titleTranslations: { ja: { text: "受付" } } as never }))).toBe(false);
    expect(ok(v3({ titleTranslations: { en: { text: " " } } }))).toBe(false);
    // Markup stays refused in every translation except a title's (R-BF-10, owner disposition 2026-12-01: preserve and escape).
    const markupLabel = v3();
    (markupLabel.sections[0]!.elements[0] as { translations?: unknown }).translations = { en: { label: { text: "<b>x" } } };
    expect(ok(markupLabel)).toBe(false);
    expect(ok(v3({ titleTranslations: { en: { text: "<b>x" } } }))).toBe(true);
    expect(ok(v3({ titleTranslations: { en: { text: "abc‮def" } } }))).toBe(false);
    expect(ok(v3({ titleTranslations: { ar: { text: "abc‏def" } } }))).toBe(false);
    expect(ok(v3({ titleTranslations: { hi: { text: "क्‍ष" }, ar: { text: "لا‌م" } } }))).toBe(true);
    expect(translationTextProblem("x".repeat(201), 200)).toBe("tooLong");
    expect(translationTextProblem("ok", 200)).toBeNull();
  });

  it("writes v3: source language always present, NFC texts, sorted maps, translations of removed sources pruned", () => {
    const layout = v3();
    const field = layout.sections[0]!.elements[0]!;
    // The help text was deleted in the designer: its translations go; the label's stay.
    const { helpText: _removed, ...withoutHelp } = field as { helpText?: string };
    void _removed;
    layout.sections[0]!.elements[0] = withoutHelp as typeof field;
    layout.titleTranslations = { fr: { text: "Café" }, en: { text: "Intake" } };
    const written = JSON.parse(serializeLayout(layout)) as FormLayout;
    expect(written.layoutSchemaVersion).toBe(3);
    expect(written.sourceLanguage).toBe("es");
    expect(Object.keys(written.titleTranslations!)).toEqual(["en", "fr"]);
    expect(written.titleTranslations!.fr!.text).toBe("Café");
    expect(written.sections[0]!.elements[0]).toMatchObject({ translations: { ar: { label: { text: "الاسم" } }, en: { label: { text: "Given name" } } } });
    expect(JSON.stringify(written.sections[0]!.elements[0])).not.toContain("helpText");
    const fromV2 = JSON.parse(serializeLayout({ layoutSchemaVersion: 2, title: "T", sections: [{ sectionKey: "m", gridColumns: 4, elements: [] }] })) as FormLayout;
    expect(fromV2).toMatchObject({ layoutSchemaVersion: 3, sourceLanguage: "en" });
  });

  it("keeps translations through a canonical round trip (sourceLanguage, titleTranslations, option and element translations)", () => {
    const once = canonicalDraft(v3());
    expect(canonicalDraft(parseLayout(serializeLayout(once)))).toEqual(once);
  });
});

describe("source digest", () => {
  it("is SHA-256 over the NFC UTF-8 bytes (known vectors; composed and decomposed text agree)", () => {
    expect(sha256Hex(new TextEncoder().encode("abc"))).toBe("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad");
    expect(sha256Hex(new Uint8Array())).toBe("e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855");
    expect(sha256Hex(new TextEncoder().encode("a".repeat(1000)))).toBe("41edece42d63e8d9bf515a9ba6932e1c20cbc9f5a5d134645adb5db1b9737ea3");
    expect(sourceDigest("Café")).toBe(sourceDigest("Café"));
  });
});

describe("§4F fallback chain", () => {
  it("orders display language, base/regional match, en, source", () => {
    expect(fallbackChain("fr", "es")).toEqual(["fr", "en", "es"]);
    expect(fallbackChain("en", "ar")).toEqual(["en", "ar"]);
    expect(fallbackChain("zh-Hans", "en")).toEqual(["zh-Hans", "en"]);
  });

  it("shows English, marked lang=en, for a Spanish-source form viewed in French with only an English translation (AC-C14-10)", () => {
    expect(pickText("Admisión", { en: { text: "Intake" } }, "fr", "es")).toEqual({ text: "Intake", lang: "en", dir: "ltr", fallback: true });
    expect(pickText("Admisión", { fr: { text: "Accueil" }, en: { text: "Intake" } }, "fr", "es")).toMatchObject({ text: "Accueil", lang: "fr", fallback: false });
    expect(pickText("Admisión", undefined, "de", "es")).toMatchObject({ text: "Admisión", lang: "es", fallback: true });
    expect(pickText("Admisión", { en: { text: "Intake" } }, "es", "es")).toMatchObject({ text: "Admisión", lang: "es", fallback: false });
  });

  it("follows the platform's shared selection rule (selectByFallbackChain): blank translations and source-language matches", () => {
    // A blank (whitespace-only) translation does not count: the chain continues to English.
    expect(pickText("Admisión", { fr: { text: "  " }, en: { text: "Intake" } }, "fr", "es")).toMatchObject({ text: "Intake", lang: "en", fallback: true });
    // The source language is matched by primary subtag: a regional request for the source language shows the source text.
    expect(pickText("Accueil", { en: { text: "Intake" } }, "fr-CA", "fr")).toMatchObject({ text: "Accueil", lang: "fr", fallback: false });
    // A base/regional match of the display language is used before English.
    expect(pickText("Intake", { "zh-Hans": { text: "受理" } }, "zh", "en")).toMatchObject({ text: "受理", lang: "zh-Hans", dir: "ltr", fallback: false });
  });

  it("resolves every text of a layout per text, including option labels from snapshot translations", () => {
    const text = createFormText(v3(), "fr");
    const [name, status] = v3().sections[0]!.elements as [never, never];
    expect(text.title()).toMatchObject({ text: "Intake", lang: "en" });
    expect(text.sectionTitle(v3().sections[0]!)).toMatchObject({ text: "Personne", lang: "fr" });
    expect(text.label(name)).toMatchObject({ text: "Given name", lang: "en", fallback: true });
    expect(text.label(status)).toMatchObject({ text: "Statut", lang: "fr", fallback: false });
    expect(text.option(status, ACTIVE, "Activo")).toMatchObject({ text: "Actif", lang: "fr" });
    expect(text.option(status, CLOSED, "Cerrado")).toMatchObject({ text: "Closed", lang: "en" });
  });
});

describe("form display language", () => {
  it("offers the source language plus languages translated in the authorized projection only", () => {
    // `de` exists only on the SECRET field, which this viewer has no definition for: it is never offered.
    expect(offeredFormLanguages(v3(), fields)).toEqual(["en", "fr", "es", "ar"]);
    expect(offeredFormLanguages(v3())).toEqual(["en", "fr", "es", "de", "ar"]);
    const sourceOnly: FormLayout = { layoutSchemaVersion: 2, title: "T", sections: [{ sectionKey: "m", gridColumns: 4, elements: [] }] };
    expect(offeredFormLanguages(sourceOnly)).toEqual(["en"]);
  });

  it("defaults to the preference when offered, else a base match, else en, else the source; a request must be offered", () => {
    expect(defaultFormDisplayLanguage(["en", "fr", "es"], "fr", "es")).toBe("fr");
    expect(defaultFormDisplayLanguage(["en", "es"], "de", "es")).toBe("en");
    expect(defaultFormDisplayLanguage(["es"], "fr", "es")).toBe("es");
    expect(resolveFormDisplayLanguage(["en", "es"], "ar", "fr", "es")).toBe("en");
    expect(resolveFormDisplayLanguage(["en", "es", "ar"], "ar", "fr", "es")).toBe("ar");
  });

  it("the hook follows the viewer's preference and validates a requested language against the projection", () => {
    preference("ar");
    const { result, rerender } = renderHook(({ requested }: { requested: string | null }) => useFormDisplayLanguage(v3(), { fields, requested }), { initialProps: { requested: null as string | null } });
    expect(result.current).toMatchObject({ language: "ar", defaultLanguage: "ar", offered: ["en", "fr", "es", "ar"], requestedHonoured: true });
    rerender({ requested: "de" });
    expect(result.current).toMatchObject({ language: "ar", requestedHonoured: false });
    rerender({ requested: "fr" });
    expect(result.current.language).toBe("fr");
  });

  it("the selector lists only the offered languages by native name, each in its own lang/dir, and reports a choice", async () => {
    const chosen: string[] = [];
    render(<FormLanguageSelector offered={["en", "fr", "es", "ar"]} value="en" onChange={(code) => chosen.push(code)} />);
    // The shared Select (Radix): jsdom lacks the pointer-capture and scrolling APIs it calls while opening.
    Element.prototype.hasPointerCapture ??= () => false;
    Element.prototype.releasePointerCapture ??= () => undefined;
    Element.prototype.scrollIntoView ??= () => undefined;
    const user = userEvent.setup();
    const select = screen.getByRole("combobox", { name: "Form language" });
    await user.click(select);
    const options = await screen.findAllByRole("option");
    expect(options.map((option) => option.textContent)).toEqual(["English", "Français", "Español", "العربية"]);
    expect(options[3]).toHaveAttribute("lang", "ar");
    expect(options[3]).toHaveAttribute("dir", "rtl");
    await user.click(screen.getByRole("option", { name: "Français" }));
    expect(chosen).toEqual(["fr"]);
  });

  it("renders nothing when only one language is offered", () => {
    const { container } = render(<FormLanguageSelector offered={["en"]} value="en" onChange={() => undefined} />);
    expect(container).toBeEmptyDOMElement();
  });
});

describe("FormRenderer language marking and right-to-left", () => {
  it("marks the form region with the display language and each fallback fragment with its own language", () => {
    const { container } = render(<FormRenderer layout={v3()} fields={fields} values={{}} displayLanguage="fr" breakpoint="desktop" />);
    const region = container.querySelector("[data-form-language]")!;
    expect(region).toHaveAttribute("lang", "fr");
    expect(region).toHaveAttribute("dir", "ltr");
    const fallback = screen.getByText("Given name");
    expect(fallback).toHaveAttribute("lang", "en");
    expect(fallback).toHaveAttribute("dir", "ltr");
    // A text in the display language is not wrapped.
    expect(screen.getByText("Personne").getAttribute("lang")).toBeNull();
    // The field without a definition for this viewer is not drawn, and its German text is nowhere.
    expect(container.textContent).not.toContain("Geheimnis");
  });

  it("renders Arabic right-to-left without changing the DOM order; user values keep their own direction", () => {
    const { container } = render(<FormRenderer layout={v3()} fields={fields} values={{ given_name: "Ada" }} displayLanguage="ar" breakpoint="desktop" />);
    const region = container.querySelector("[data-form-language]")!;
    expect(region).toHaveAttribute("dir", "rtl");
    expect(region).toHaveAttribute("lang", "ar");
    const input = screen.getByLabelText(/الاسم/);
    expect(input).toHaveAttribute("dir", "auto");
    expect(input).toHaveValue("Ada");
    // Logical grid columns: the first field still has grid column 1 (the inline start, which is the right in RTL).
    const cells = [...container.querySelectorAll("[data-field-key]")];
    expect(cells.map((cell) => cell.getAttribute("data-field-key"))).toEqual(["given_name", "status"]);
    expect((cells[0] as HTMLElement).style.gridColumn).toBe("1 / span 2");
  });

  it("shows read-only option labels in the display language and isolates user-entered values", () => {
    render(<FormRenderer layout={v3()} fields={fields} values={{ given_name: "שלום Ada", status: "active" }} displayLanguage="fr" readOnly breakpoint="desktop" />);
    expect(screen.getByText("Actif")).toBeInTheDocument();
    expect(screen.getByText("שלום Ada").tagName).toBe("BDI");
  });

  it("never changes ids, values or rule outcomes across display languages", () => {
    const fr = validateValues(v3(), fields, {}, "create", { applyRules: true, language: "fr" });
    const ar = validateValues(v3(), fields, {}, "create", { applyRules: true, language: "ar" });
    expect(Object.keys(fr)).toEqual(Object.keys(ar));
    expect(Object.keys(fr)).toEqual(["given_name"]);
  });

  it("re-renders presentation only when the display language changes", () => {
    const { rerender, container } = render(<FormRenderer layout={v3()} fields={fields} values={{ given_name: "Ada" }} displayLanguage="fr" breakpoint="desktop" />);
    const before = screen.getByDisplayValue("Ada");
    act(() => rerender(<FormRenderer layout={v3()} fields={fields} values={{ given_name: "Ada" }} displayLanguage="en" breakpoint="desktop" />));
    expect(container.querySelector("[data-form-language]")).toHaveAttribute("lang", "en");
    expect(screen.getByDisplayValue("Ada")).toBe(before);
  });
});

describe("translatable text inventory", () => {
  it("lists title, sections, labels, help, placeholders and option labels (draft options from the catalog)", () => {
    const draft = v3();
    const field = draft.sections[0]!.elements[1]!;
    if (field.kind === "field") {
      delete field.options;
      field.optionTranslations = { [ACTIVE]: { fr: { text: "Actif" } } };
    }
    const texts = translatableTexts(draft, (id) => (id === STATUS ? [{ fieldOptionId: ACTIVE, label: "Activo" }, { fieldOptionId: CLOSED, label: "Cerrado" }] : undefined));
    expect(texts.map((text) => text.key)).toEqual([
      "form|title",
      "section|main|title",
      `element|${NAME}|label`,
      `element|${NAME}|helpText`,
      `element|${STATUS}|label`,
      `option|${STATUS}|${ACTIVE}`,
      `option|${STATUS}|${CLOSED}`,
      `element|${SECRET}|label`,
    ]);
    expect(texts.find((text) => text.fieldOptionId === ACTIVE)!.translations).toEqual({ fr: { text: "Actif" } });
  });
});
