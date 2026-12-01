import { FALLBACK_SETTINGS, setActiveFormatting } from "@enterpriseforms/ui";
import { render } from "@testing-library/react";
import { afterEach, describe, expect, it } from "vitest";
import { FormName, formNameOf, selectFormName, useFormNameText, type FormNameSource } from "./formName";

afterEach(() => setActiveFormatting(FALLBACK_SETTINGS));

const withLanguage = (language: string) => setActiveFormatting({ ...FALLBACK_SETTINGS, language });

const intake: FormNameSource = {
  name: "Intake",
  sourceLanguage: "en",
  translations: { fr: { formDefinitionName: "Accueil" }, ar: { formDefinitionName: "الاستقبال" } },
};

describe("selectFormName (§4F chain from the language preference)", () => {
  it("shows the translation of the preference language, else the source name in the source language", () => {
    expect(selectFormName(intake, "fr")).toEqual({ text: "Accueil", language: "fr" });
    expect(selectFormName(intake, "en")).toEqual({ text: "Intake", language: "en" });
    expect(selectFormName(intake, "ar")).toEqual({ text: "الاستقبال", language: "ar" });
    // German has no translation: English (here the source) follows.
    expect(selectFormName(intake, "de")).toEqual({ text: "Intake", language: "en" });
  });

  it("follows preference → base match → en → source: a Spanish-source form seen in French with only English shows English", () => {
    const spanish: FormNameSource = { name: "Admisión", sourceLanguage: "es", translations: { en: { formDefinitionName: "Admission" } } };
    expect(selectFormName(spanish, "fr")).toEqual({ text: "Admission", language: "en" });
    expect(selectFormName(spanish, "fr-CA")).toEqual({ text: "Admission", language: "en" });
    expect(selectFormName({ ...spanish, translations: {} }, "fr")).toEqual({ text: "Admisión", language: "es" });
    expect(selectFormName({ name: "Admisión", sourceLanguage: "es", translations: { fr: { formDefinitionName: "Admission (fr)" } } }, "fr-CA")).toEqual({ text: "Admission (fr)", language: "fr" });
  });

  it("never shows a translation in the source language itself, nor an empty one", () => {
    const odd: FormNameSource = { name: "Intake", sourceLanguage: "en", translations: { en: { formDefinitionName: "Other" }, fr: { formDefinitionName: "  " } } };
    expect(selectFormName(odd, "fr")).toEqual({ text: "Intake", language: "en" });
  });

  it("tolerates responses without the new fields", () => {
    expect(selectFormName({ name: "Intake" }, "fr")).toEqual({ text: "Intake", language: undefined });
    expect(formNameOf({ formDefinitionName: "Intake" })).toEqual({ name: "Intake", sourceLanguage: undefined, translations: undefined });
  });
});

describe("FormName", () => {
  it("marks the name shown with its lang and dir and isolates it", () => {
    withLanguage("fr");
    const { container, rerender } = render(<FormName source={intake} />);
    expect(container.querySelector("bdi")).toHaveAttribute("lang", "fr");
    expect(container.querySelector("bdi")).toHaveAttribute("dir", "ltr");
    expect(container).toHaveTextContent("Accueil");
    withLanguage("ar");
    rerender(<FormName source={intake} />);
    expect(container.querySelector("bdi")).toHaveAttribute("lang", "ar");
    expect(container.querySelector("bdi")).toHaveAttribute("dir", "rtl");
  });

  it("isolates a name of unknown language with dir=auto and no lang", () => {
    const { container } = render(<FormName source={{ name: "Intake" }} />);
    expect(container.querySelector("bdi")).toHaveAttribute("dir", "auto");
    expect(container.querySelector("bdi")).not.toHaveAttribute("lang");
  });

  it("gives the same text for string contexts", () => {
    withLanguage("fr-CA");
    function Probe() {
      const text = useFormNameText();
      return <span aria-label={text(intake)} />;
    }
    const { container } = render(<Probe />);
    expect(container.querySelector("span")).toHaveAttribute("aria-label", "Accueil");
  });
});
