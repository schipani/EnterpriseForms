import { resetLanguageSource, setLanguageSource } from "@enterpriseforms/i18n";
import { render } from "@testing-library/react";
import { afterEach, describe, expect, it } from "vitest";
import { FormName, formNameOption, formNameText, selectFormName } from "./formName";

/** C14 §3.5/§3.6 (AC-C14-05, AC-C14-19): form names by the §4F chain, marked with the language actually shown. */

const translations = { fr: { formDefinitionName: "Prévenu" }, ar: { formDefinitionName: "المتهم" } };

afterEach(() => resetLanguageSource());

describe("sharing form names", () => {
  it("selects the language preference, then a base/regional match, then en, then the source", () => {
    expect(selectFormName({ name: "Accused", sourceLanguage: "en", translations }, "fr")).toEqual({ text: "Prévenu", language: "fr" });
    expect(selectFormName({ name: "Accused", sourceLanguage: "en", translations }, "en")).toEqual({ text: "Accused", language: "en" });
    expect(selectFormName({ name: "Acusado", sourceLanguage: "es", translations: { en: { formDefinitionName: "Accused" } } }, "fr")).toEqual({ text: "Accused", language: "en" });
    expect(selectFormName({ name: "المتهم", sourceLanguage: "ar", translations: {} }, "fr")).toEqual({ text: "المتهم", language: "ar" });
    expect(selectFormName({ name: "Prévenu", sourceLanguage: "fr", translations: { en: { formDefinitionName: "Accused" } } }, "fr")).toEqual({ text: "Prévenu", language: "fr" });
    expect(selectFormName({ name: "Accused", sourceLanguage: "en", translations: { fr: { formDefinitionName: "  " } } }, "fr")).toEqual({ text: "Accused", language: "en" });
    expect(selectFormName({ name: "Accused", sourceLanguage: null, translations: null }, "fr")).toEqual({ text: "Accused", language: null });
  });

  it("renders the stored name unchanged and direction-neutral when the response carries no translations", () => {
    const { container } = render(<FormName name="Accused" />);
    const bdi = container.querySelector("bdi")!;
    expect(bdi.textContent).toBe("Accused");
    expect(bdi.getAttribute("dir")).toBe("auto");
    expect(bdi.hasAttribute("lang")).toBe(false);
  });

  it("renders the French name in a French interface and an English fallback marked lang=en", () => {
    setLanguageSource({ getLanguage: () => "fr-CA", subscribe: () => () => undefined });
    const { container } = render(
      <>
        <FormName name="Accused" sourceLanguage="en" translations={translations} />
        <FormName name="المتهم" sourceLanguage="ar" translations={{ en: { formDefinitionName: "Accused" } }} />
      </>,
    );
    const [french, english] = [...container.querySelectorAll("bdi")];
    expect(french!.textContent).toBe("Prévenu");
    expect(french!.getAttribute("lang")).toBe("fr");
    expect(french!.getAttribute("dir")).toBe("ltr");
    expect(english!.textContent).toBe("Accused");
    expect(english!.getAttribute("lang")).toBe("en");
    expect(formNameText("Accused", "en", translations)).toBe("Prévenu");
    expect(formNameText("Accused")).toBe("Accused");
    expect(formNameOption("المتهم", "ar", {})).toEqual({ label: "المتهم", textValue: "المتهم", lang: "ar", dir: "rtl" });
    expect(formNameOption("Accused")).toEqual({ label: "Accused", textValue: "Accused" });
  });

  it("starts from the language preference, not the interface language: a Spanish preference shows the Spanish name", () => {
    setLanguageSource({ getLanguage: () => "es", subscribe: () => () => undefined });
    const { container } = render(<FormName name="Accused" sourceLanguage="en" translations={{ es: { formDefinitionName: "Acusado" }, fr: { formDefinitionName: "Prévenu" } }} />);
    const bdi = container.querySelector("bdi")!;
    expect(bdi.textContent).toBe("Acusado");
    expect(bdi.getAttribute("lang")).toBe("es");
    expect(formNameText("Accused", "en", { es: { formDefinitionName: "Acusado" } })).toBe("Acusado");
    expect(selectFormName({ name: "Accused", sourceLanguage: "en", translations: { en: { formDefinitionName: "Other" }, fr: { formDefinitionName: "Prévenu" } } }, "es")).toEqual({ text: "Accused", language: "en" });
    expect(selectFormName({ name: "Accused", sourceLanguage: "en", translations: { "pt": { formDefinitionName: "Acusado" } } }, "pt-BR")).toEqual({ text: "Acusado", language: "pt" });
  });

  it("marks an Arabic name shown as the source with dir=rtl", () => {
    setLanguageSource({ getLanguage: () => "en", subscribe: () => () => undefined });
    const { container } = render(<FormName name="المتهم" sourceLanguage="ar" translations={{ fr: { formDefinitionName: "Prévenu" } }} />);
    const bdi = container.querySelector("bdi")!;
    expect(bdi.textContent).toBe("المتهم");
    expect(bdi.getAttribute("lang")).toBe("ar");
    expect(bdi.getAttribute("dir")).toBe("rtl");
  });
});
