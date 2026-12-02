import { resetLanguageSource } from "@enterpriseforms/i18n";
import { render } from "@testing-library/react";
import { afterEach, describe, expect, it } from "vitest";
import { FormRenderer } from "./FormRenderer";
import { formLayoutSchema, parseLayout, serializeLayout, translationTextProblem, type FormLayout } from "./layout";
import { translatableTexts } from "./translations";
import type { RendererField } from "./validation";

/**
 * R-BF-10 (owner disposition 2026-12-01: preserve and escape; stripping withdrawn): the layout title and section titles — a new
 * form's first draft takes both from the form name — and their translations may contain `<` and `>`. They are kept verbatim and
 * rendered as text, never as markup. Every other layout text keeps the markup refusal.
 */

const NAME = "0199a2b3-c4d5-7e6f-8123-456789abc101";
const TITLE = 'A<B> & <script>alert(1)</script> "q"';

const fields: RendererField[] = [{ fieldDefinitionId: NAME, fieldKey: "given_name", fieldDisplayName: "Given name", fieldDataType: "String", options: [] }];

function layout(overrides: Partial<FormLayout> = {}): FormLayout {
  return {
    layoutSchemaVersion: 3,
    sourceLanguage: "en",
    title: TITLE,
    titleTranslations: { fr: { text: "Accueil <a> & b" } },
    sections: [
      {
        sectionKey: "main",
        title: TITLE,
        gridColumns: 4,
        translations: { fr: { title: { text: "Principal <1>" } } },
        elements: [{ kind: "field", fieldDefinitionId: NAME, control: "text", label: "Given name", required: false, layout: { columnSpan: 4, startOnNewRow: false } }],
      },
    ],
    ...overrides,
  };
}

afterEach(() => resetLanguageSource());

describe("titles with angle brackets (R-BF-10)", () => {
  it("parses and round-trips a layout whose titles and title translations contain markup characters, verbatim", () => {
    const parsed = parseLayout(serializeLayout(layout()));
    expect(parsed.title).toBe(TITLE);
    expect(parsed.sections[0]!.title).toBe(TITLE);
    expect(parsed.titleTranslations?.fr?.text).toBe("Accueil <a> & b");
    expect(parsed.sections[0]!.translations?.fr?.title?.text).toBe("Principal <1>");
    // A v1/v2 layout's root title (read without a rule by the server) is accepted too.
    expect(formLayoutSchema.safeParse({ layoutSchemaVersion: 2, title: "x<y>", sections: [{ sectionKey: "main", elements: [] }] }).success).toBe(true);
  });

  it("keeps refusing markup in every other layout text", () => {
    const ok = (value: unknown) => formLayoutSchema.safeParse(value).success;
    const withLabel = layout();
    (withLabel.sections[0]!.elements[0] as { label: string }).label = "Given <name>";
    expect(ok(withLabel)).toBe(false);
    const withDescription = layout();
    withDescription.sections[0]!.description = "About <the> case";
    expect(ok(withDescription)).toBe(false);
    expect(translationTextProblem("Accueil <a>", 200)).toBe("markup");
    expect(translationTextProblem("Accueil <a>", 200, { allowAngleBrackets: true })).toBeNull();
    // Every other rule still applies to a title translation.
    expect(translationTextProblem("Accueil \u202E<a>", 200, { allowAngleBrackets: true })).toBe("invisible");
    expect(translationTextProblem(" ", 200, { allowAngleBrackets: true })).toBe("empty");
    expect(translationTextProblem("<".repeat(201), 200, { allowAngleBrackets: true })).toBe("tooLong");
  });

  it("renders a section title with markup characters as literal text: no element is created from it", () => {
    const { container } = render(<FormRenderer layout={layout()} fields={fields} values={{}} breakpoint="desktop" />);
    const legend = container.querySelector("legend")!;
    expect(legend.textContent).toBe(TITLE);
    expect(container.querySelector("script")).toBeNull();
    expect(container.querySelector("b")).toBeNull();
    expect([...legend.querySelectorAll("*")].every((node) => node.tagName === "SPAN" && node.childElementCount === 0)).toBe(true); // at most a language-marking span
  });

  it("renders a translated section title with markup characters as literal text", () => {
    const { container } = render(<FormRenderer layout={layout()} fields={fields} values={{}} displayLanguage="fr" breakpoint="desktop" />);
    expect(container.querySelector("legend")!.textContent).toBe("Principal <1>");
    expect([...container.querySelector("legend")!.querySelectorAll("*")].every((node) => node.tagName === "SPAN" && node.childElementCount === 0)).toBe(true);
  });

  it("reads and renders a Stage A v1 layout whose titles are a form name with markup characters, as literal text", () => {
    // The pre-C14 Stage A shape: both titles are the form name.
    const stageA = JSON.stringify({
      layoutSchemaVersion: 1,
      title: TITLE,
      sections: [{ sectionKey: "main", title: TITLE, gridColumns: 4, elements: [{ kind: "field", fieldDefinitionId: NAME, control: "text", label: "Given name", layout: { columnSpan: 4, startOnNewRow: false } }] }],
    });
    const parsed = parseLayout(stageA);
    expect([parsed.layoutSchemaVersion, parsed.title, parsed.sections[0]!.title]).toEqual([1, TITLE, TITLE]);
    const { container } = render(<FormRenderer layout={parsed} fields={fields} values={{}} breakpoint="desktop" />);
    expect(container.querySelector("legend")!.textContent).toBe(TITLE);
    expect(container.querySelector("script, b")).toBeNull();
    // Other v1 texts still refuse markup.
    expect(formLayoutSchema.safeParse(JSON.parse(stageA.replace('"label":"Given name"', '"label":"Given <name>"'))).success).toBe(false);
  });

  it("lists the titles as translatable texts unchanged", () => {
    const texts = translatableTexts(layout());
    expect(texts.find((text) => text.key === "form|title")?.source).toBe(TITLE);
    expect(texts.find((text) => text.key === "section|main|title")?.source).toBe(TITLE);
  });
});
