import { resetLanguageSource, setLanguageSource } from "@enterpriseforms/i18n";
import { act, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it } from "vitest";
import { selectFormName } from "../support";
import { selectFormName as auditSelect } from "../audit/i18n/formName";
import { FORM_NAME_SLOT, FormName, FormNameMessage, childFormNameSource, fallbackChain, formNameText, resolveFormDescription, resolveFormName, type FormNameSource } from "./formName";

/** Phase C14 §3.5/§3.6 (AC-C14-05, AC-C14-19): the one form-name display helper. */

function preference(initial: string) {
  let language = initial;
  const listeners = new Set<() => void>();
  const source = {
    getLanguage: () => language,
    subscribe: (listener: () => void) => (listeners.add(listener), () => listeners.delete(listener)),
    set(next: string) {
      language = next;
      for (const listener of listeners) listener();
    },
  };
  setLanguageSource(source);
  return source;
}

afterEach(() => resetLanguageSource());

const intake: FormNameSource = {
  formDefinitionName: "Case intake",
  formDefinitionDescription: "Opens a new case",
  formNameSourceLanguage: "en",
  formNameTranslations: {
    fr: { formDefinitionName: "Accueil des dossiers", formDefinitionDescription: null },
    ar: { formDefinitionName: "استقبال القضايا", formDefinitionDescription: "يفتح قضية جديدة" },
  },
};

describe("form name fallback chain", () => {
  it("orders preference, base/regional matches, then English", () => {
    expect(fallbackChain("fr", ["fr", "de"])).toEqual(["fr", "en"]);
    expect(fallbackChain("zh-Hans", ["zh-Hant", "en"])).toEqual(["zh-Hans", "zh-Hant", "en"]);
    expect(fallbackChain("en", [])).toEqual(["en"]);
  });

  it("shows the translation of the preferred language with its own lang and dir", () => {
    expect(resolveFormName(intake, "fr")).toEqual({ text: "Accueil des dossiers", language: "fr", dir: "ltr", fallback: false });
    expect(resolveFormName(intake, "ar")).toEqual({ text: "استقبال القضايا", language: "ar", dir: "rtl", fallback: false });
  });

  it("falls back to English, then to the source text, marking the language actually shown", () => {
    // Spanish preference, no Spanish translation: the English source name, marked en and as a fallback.
    expect(resolveFormName(intake, "es")).toEqual({ text: "Case intake", language: "en", dir: "ltr", fallback: true });
    // A Spanish-source form viewed in French with only an English translation shows the English one (marked en).
    const spanish: FormNameSource = { formDefinitionName: "Admisión", formNameSourceLanguage: "es", formNameTranslations: { en: { formDefinitionName: "Admission" } } };
    expect(resolveFormName(spanish, "fr")).toEqual({ text: "Admission", language: "en", dir: "ltr", fallback: true });
    // Nothing usable: the source text in its source language.
    expect(resolveFormName({ ...spanish, formNameTranslations: {} }, "fr")).toEqual({ text: "Admisión", language: "es", dir: "ltr", fallback: true });
  });

  it("never shows a translation in the source language ('same as source')", () => {
    const stale: FormNameSource = { formDefinitionName: "Accueil", formNameSourceLanguage: "fr", formNameTranslations: { fr: { formDefinitionName: "Ancien nom" } } };
    expect(resolveFormName(stale, "fr").text).toBe("Accueil");
  });

  it("chooses each text separately: a missing translated description falls back on its own", () => {
    expect(resolveFormDescription(intake, "fr")).toEqual({ text: "Opens a new case", language: "en", dir: "ltr", fallback: true });
    expect(resolveFormDescription(intake, "ar")?.text).toBe("يفتح قضية جديدة");
    expect(resolveFormDescription({ formDefinitionName: "X", formDefinitionDescription: "" }, "fr")).toBeNull();
  });

  it("renders the source text with dir=auto when the response does not say its language", () => {
    expect(resolveFormName({ formDefinitionName: "Legacy" }, "fr")).toEqual({ text: "Legacy", language: null, dir: "auto", fallback: false });
  });

  it("adapts a relationship's child form name", () => {
    const child = childFormNameSource({ childFormDefinitionName: "Address", childFormNameSourceLanguage: "en", childFormNameTranslations: { fr: { formDefinitionName: "Adresse", formDefinitionDescription: null } } });
    expect(resolveFormName(child, "fr").text).toBe("Adresse");
  });
});

describe("FormName component", () => {
  it("is bidi-isolated with the lang/dir of the text shown and follows a preference change", () => {
    const source = preference("fr");
    render(<FormName form={intake} />);
    const name = screen.getByText("Accueil des dossiers");
    expect(name.tagName).toBe("BDI");
    expect(name).toHaveAttribute("lang", "fr");
    expect(name).toHaveAttribute("dir", "ltr");
    act(() => source.set("ar"));
    const arabic = screen.getByText("استقبال القضايا");
    expect(arabic).toHaveAttribute("lang", "ar");
    expect(arabic).toHaveAttribute("dir", "rtl");
    act(() => source.set("de"));
    expect(screen.getByText("Case intake")).toHaveAttribute("lang", "en");
  });

  it("puts the name element inside an interface message and gives plain text where no markup fits", () => {
    preference("fr");
    render(
      <p data-testid="message">
        <FormNameMessage message={`Nouvelle fiche : ${FORM_NAME_SLOT}`} form={intake} />
      </p>,
    );
    expect(screen.getByTestId("message")).toHaveTextContent("Nouvelle fiche : Accueil des dossiers");
    expect(screen.getByText("Accueil des dossiers").tagName).toBe("BDI");
    expect(formNameText(intake)).toBe("Accueil des dossiers");
  });

  it("renders nothing for an absent description", () => {
    preference("fr");
    const { container } = render(<FormName form={{ formDefinitionName: "X" }} description />);
    expect(container).toBeEmptyDOMElement();
  });
});

describe("one form-name selection (AC-C14-19)", () => {
  it("gives the same text and language as the support selection and the per-feature adapters for every case", () => {
    const sources: FormNameSource[] = [
      intake,
      { formDefinitionName: "Admisión", formNameSourceLanguage: "es", formNameTranslations: { en: { formDefinitionName: "Admission" } } },
      { formDefinitionName: "Accueil", formNameSourceLanguage: "fr", formNameTranslations: { fr: { formDefinitionName: "Ancien nom" }, en: { formDefinitionName: "Intake" } } },
      { formDefinitionName: "Legacy" },
    ];
    for (const source of sources) {
      for (const preference of ["en", "fr", "es", "ar", "de", "zh-Hans"]) {
        const shared = selectFormName({ name: source.formDefinitionName, sourceLanguage: source.formNameSourceLanguage, translations: source.formNameTranslations }, preference);
        const shown = resolveFormName(source, preference);
        expect({ text: shown.text, language: shown.language }).toEqual({ text: shared.text, language: shared.language ?? null });
        expect(auditSelect({ name: source.formDefinitionName, sourceLanguage: source.formNameSourceLanguage, translations: source.formNameTranslations as never }, preference)).toEqual({ text: shared.text, language: shared.language ?? null });
      }
    }
  });
});

describe("a form name with markup characters (R-BF-10, preserve and escape)", () => {
  it("renders the name as literal text: no element is created from it, and plain-text uses get it verbatim", () => {
    preference("en");
    const name = 'A<B> & <script>alert(1)</script> "q"';
    const { container } = render(<FormNameMessage message={`New record: ${FORM_NAME_SLOT}`} form={{ formDefinitionName: name, formNameSourceLanguage: "en" }} />);
    const shown = container.querySelector("bdi")!;
    expect(shown.textContent).toBe(name);
    expect(shown.childElementCount).toBe(0);
    expect(container.querySelector("script")).toBeNull();
    expect(container.querySelector("b")).toBeNull();
    expect(container.textContent).toBe(`New record: ${name}`);
    expect(formNameText({ formDefinitionName: name })).toBe(name);
  });

  it("renders a translated name and description with markup characters as literal text", () => {
    preference("fr");
    const translated: FormNameSource = {
      formDefinitionName: "Intake",
      formDefinitionDescription: "Opens a case",
      formNameSourceLanguage: "en",
      formNameTranslations: { fr: { formDefinitionName: "Accueil <b>gras</b> & <script>x</script>", formDefinitionDescription: "<i>Ouvre</i> un dossier" } },
    };
    const { container } = render(
      <>
        <FormName form={translated} />
        <FormName form={translated} description />
      </>,
    );
    const [name, description] = [...container.querySelectorAll("bdi")];
    expect(name!.textContent).toBe("Accueil <b>gras</b> & <script>x</script>");
    expect(description!.textContent).toBe("<i>Ouvre</i> un dossier");
    expect(container.querySelector("script, b, i")).toBeNull();
    expect(name).toHaveAttribute("lang", "fr");
  });
});
