import { expect, test, type Locator, type Page } from "@playwright/test";
import { validationMessage } from "./c14-catalogs";
import {
  createMultilingualForm,
  createRecord,
  expectAxeClean,
  expectInterfaceLanguage,
  expectInterfaceTextMarkedInRegion,
  expectNoEnglishInterfaceText,
  expectNoHorizontalScroll,
  expectTabOrderEqualsDomOrder,
  formRegion,
  isBidiIsolated,
  languageOf,
  inlineSpacing,
  openPage,
  openRecord,
  personaSession,
  run,
  setLanguagePreference,
  tabTo,
  userIdOf,
  type PersonaSession,
} from "./c14-support";

/**
 * Phase C14 form display language (OD-C14-15 B, AC-C14-05, -10, -18, -19, -20, -23): the form's texts are shown in a language
 * chosen per view, independently of the interface language; the selector offers only the languages of the caller's projection and
 * is keyboard-operable; the choice lives in the URL as `formLang` (invalid or unavailable → default); every text follows the §4F
 * chain (display language → base/regional → `en` → source) and carries the `lang`/`dir` of the language actually shown; user values
 * are never translated and are bidi-isolated; an Arabic form renders right-to-left with Tab order equal to source order; built-in
 * validation messages come in the form display language; form names outside the form region carry their own language.
 *
 * Setup (through the business API, layout schema v3): the designer publishes three synthetic forms — an English-source form with
 * complete French and Arabic translations except one label (French missing), a source-only form, and a Spanish-source form with an
 * English translation only — plus French form-name translations; the clerk creates one record of each. C14 final closure adds: the
 * §4F chain on RELATED-FORM LIST labels in French with an English fallback (AC-C14-10; its own forms, created in the test) and the
 * mirrored computed inline spacing of the Arabic form against the same form left-to-right (AC-C14-18 logical spacing).
 */

const bilingualName = `C14 Intake ${run}`;
const bilingualNameFr = `C14 Accueil ${run}`;
const sourceOnlyName = `C14 Visit log ${run}`;
const spanishName = `C14 Registro ${run}`;
const spanishNameEn = `C14 Registration ${run}`;
const familyValue = `Ångström ${run}`;
const notesValue = "Saisie libre : يبقى كما هو — unchanged";

const ids = { bilingual: "", sourceOnly: "", spanish: "", bilingualRecord: "", sourceOnlyRecord: "", spanishRecord: "" };

test.describe.configure({ mode: "serial" });

async function asClerk(browser: Parameters<typeof personaSession>[0], language: "en" | "fr", viewport?: { width: number; height: number }): Promise<PersonaSession> {
  const session = await personaSession(browser, "clerk", { locale: "en-CA", ...(viewport ? { viewport } : {}) });
  await setLanguagePreference(session.api, language === "fr" ? "Explicit" : "OrganizationDefault", language === "fr" ? "fr" : null);
  return session;
}

async function close(session: PersonaSession): Promise<void> {
  await setLanguagePreference(session.api, "OrganizationDefault").catch(() => undefined);
  await session.context.close();
}

/** A text in the form region, exactly. */
const inRegion = (page: Page, value: string): Locator => formRegion(page).getByText(value, { exact: true }).first();

async function expectTextLanguage(locator: Locator, lang: string, dir: "ltr" | "rtl" = "ltr"): Promise<void> {
  await expect(locator).toBeVisible();
  expect(await languageOf(locator)).toEqual({ lang, dir });
}

test.describe("C14 form display language", () => {
  test("setup: the designer publishes the multilingual, source-only and Spanish-source forms; the clerk creates a record of each", async ({ browser }) => {
    test.setTimeout(300_000);
    const designer = await personaSession(browser, "designer");
    try {
      const clerkId = await userIdOf(designer.api, /Casey Clerk/);
      const bilingual = await createMultilingualForm(
        designer.api,
        {
          name: bilingualName,
          sourceLanguage: "en",
          title: "Intake",
          titleTranslations: { fr: "Accueil", ar: "استقبال" },
          sectionTitle: "Identity",
          sectionTranslations: { fr: "Identité", ar: "الهوية" },
          nameTranslations: { fr: bilingualNameFr },
          fields: [
            { key: "given_name", name: "Given name", type: "String", required: true, helpText: "As written on the identity document", translations: { fr: { label: "Prénom", helpText: "Tel qu'inscrit sur la pièce d'identité" }, ar: { label: "الاسم الأول", helpText: "كما هو مكتوب في وثيقة الهوية" } } },
            { key: "family_name", name: "Family name", type: "String", translations: { fr: { label: "Nom de famille" }, ar: { label: "اسم العائلة" } } },
            // Translated into Arabic only: in French it falls back to English, marked lang="en" (AC-C14-10).
            { key: "case_notes", name: "Case notes", type: "String", control: "textarea", span: 4, translations: { ar: { label: "ملاحظات القضية" } } },
            {
              key: "case_status",
              name: "Case status",
              type: "Option",
              translations: { fr: { label: "État du dossier" }, ar: { label: "حالة القضية" } },
              options: [
                { key: "open", text: "Open", translations: { fr: "Ouvert", ar: "مفتوح" } },
                { key: "closed", text: "Closed", translations: { fr: "Fermé", ar: "مغلق" } },
              ],
            },
          ],
        },
        [clerkId],
      );
      ids.bilingual = bilingual.formDefinitionId;
      ids.sourceOnly = (await createMultilingualForm(designer.api, { name: sourceOnlyName, sourceLanguage: "en", title: "Visit log", sectionTitle: "Visit", fields: [{ key: "visitor_name", name: "Visitor name", type: "String" }] }, [clerkId])).formDefinitionId;
      ids.spanish = (
        await createMultilingualForm(
          designer.api,
          { name: spanishName, sourceLanguage: "es", title: "Registro", titleTranslations: { en: "Registration" }, sectionTitle: "Datos", sectionTranslations: { en: "Details" }, nameTranslations: { en: spanishNameEn }, fields: [{ key: "nombre", name: "Nombre", type: "String", translations: { en: { label: "Name" } } }] },
          [clerkId],
        )
      ).formDefinitionId;
    } finally {
      await designer.context.close();
    }

    const clerk = await personaSession(browser, "clerk");
    try {
      ids.bilingualRecord = await createRecord(clerk.api, ids.bilingual, { given_name: "Zoë", family_name: familyValue, case_notes: notesValue });
      ids.sourceOnlyRecord = await createRecord(clerk.api, ids.sourceOnly, { visitor_name: `Visitor ${run}` });
      ids.spanishRecord = await createRecord(clerk.api, ids.spanish, { nombre: `Nombre ${run}` });
    } finally {
      await clerk.context.close();
    }
  });

  test("English interface with the French form, and French interface with the English form, each text marked with its language (AC-C14-05, -20)", async ({ browser }) => {
    const english = await asClerk(browser, "en");
    try {
      const page = english.page;
      const region = await openRecord(page, ids.bilingualRecord, "?formLang=fr");
      await expectInterfaceLanguage(page, "en");
      await expect(region).toHaveAttribute("lang", "fr");
      await expect(region).toHaveAttribute("dir", "ltr");
      await expectTextLanguage(inRegion(page, "Prénom"), "fr");
      await expectTextLanguage(inRegion(page, "Identité"), "fr");
      await expectTextLanguage(inRegion(page, "État du dossier"), "fr");
      // Incomplete translation: the label without French falls back to English and says so (AC-C14-10).
      await expectTextLanguage(inRegion(page, "Case notes"), "en");
      // User values: shown exactly as entered, bidi-isolated, never translated.
      const family = inRegion(page, familyValue);
      await expect(family).toBeVisible();
      expect(await isBidiIsolated(family)).toBe(true);
      await expect(formRegion(page).getByText(notesValue, { exact: true })).toBeVisible();
      await expectAxeClean(page, "record, English interface, French form");
    } finally {
      await close(english);
    }

    const french = await asClerk(browser, "fr");
    try {
      const page = french.page;
      const region = await openRecord(page, ids.bilingualRecord, "?formLang=en");
      await expectInterfaceLanguage(page, "fr");
      await expect(region).toHaveAttribute("lang", "en");
      await expectTextLanguage(inRegion(page, "Given name"), "en");
      await expectTextLanguage(inRegion(page, "Case status"), "en");
      await expect(inRegion(page, familyValue)).toBeVisible();
      // The interface around the English form is French; the form region itself is skipped by the scan.
      await expectNoEnglishInterfaceText(page, "record, French interface, English form");
      await expectAxeClean(page, "record, French interface, English form");
    } finally {
      await close(french);
    }
  });

  test("without formLang the form follows the user's language preference when the form provides it (I-C14-7)", async ({ browser }) => {
    const french = await asClerk(browser, "fr");
    try {
      const region = await openRecord(french.page, ids.bilingualRecord);
      await expect(region).toHaveAttribute("lang", "fr");
      await expectTextLanguage(inRegion(french.page, "Prénom"), "fr");
      await setLanguagePreference(french.api, "Explicit", "ar");
      const arabic = await openRecord(french.page, ids.bilingualRecord);
      // Arabic preference: English interface (I-C14-2) and an Arabic, right-to-left form.
      await expectInterfaceLanguage(french.page, "en");
      await expect(arabic).toHaveAttribute("lang", "ar");
      await expect(arabic).toHaveAttribute("dir", "rtl");
    } finally {
      await close(french);
    }
    const english = await asClerk(browser, "en");
    try {
      const region = await openRecord(english.page, ids.bilingualRecord);
      await expect(region).toHaveAttribute("lang", "en");
    } finally {
      await close(english);
    }
  });

  test("the selector offers exactly the form's languages, is keyboard-operable, keeps the choice in the URL and an invalid formLang falls back (AC-C14-15, -20)", async ({ browser }) => {
    const clerk = await asClerk(browser, "en");
    try {
      const page = clerk.page;
      const region = await openRecord(page, ids.bilingualRecord);
      // The shared Select (a combobox whose list opens in a portal).
      const select = page.locator("[data-form-language-selector]").getByRole("combobox").first();
      await expect(select).toBeVisible();
      await expect(select).toHaveText(/English/);
      // Source language plus the translated languages of this projection, in catalog order, each named in its own language.
      await select.click();
      await expect(page.getByRole("option")).toHaveCount(3);
      expect(await page.getByRole("option").evaluateAll((options) => options.map((option) => [option.textContent, option.getAttribute("lang"), option.getAttribute("dir")]))).toEqual([
        ["English", "en", "ltr"],
        ["Français", "fr", "ltr"],
        ["العربية", "ar", "rtl"],
      ]);
      await page.keyboard.press("Escape");
      await expect(page.getByRole("option")).toHaveCount(0);
      const valuesBefore = await region.locator("[dir=auto], bdi").allTextContents();

      // Keyboard only: Tab to the selector, open it, move to the next language and choose it.
      await page.locator("main").focus().catch(() => undefined);
      await tabTo(page, select);
      await page.keyboard.press("Enter");
      await expect(page.getByRole("option", { name: "English" })).toBeFocused();
      await page.keyboard.press("ArrowDown");
      await page.keyboard.press("Enter");
      await expect(select).toHaveText(/Français/);
      await expect(region).toHaveAttribute("lang", "fr");
      await expect(page).toHaveURL(/[?&]formLang=fr(&|$)/);
      await expect(inRegion(page, "Prénom")).toBeVisible();
      // Presentation only: the stored values shown are identical.
      expect(await region.locator("[dir=auto], bdi").allTextContents()).toEqual(valuesBefore);

      // Reload keeps the URL choice; an unavailable or malformed formLang uses the default.
      await page.reload();
      await expect(formRegion(page)).toHaveAttribute("lang", "fr");
      for (const invalid of ["de", "xx", "%3Cscript%3E", "FR"]) {
        const fallback = await openRecord(page, ids.bilingualRecord, `?formLang=${invalid}`);
        await expect(fallback).toHaveAttribute("lang", "en");
      }
    } finally {
      await close(clerk);
    }
  });

  test("a source-only form offers no selector and shows its source language under a French interface", async ({ browser }) => {
    const clerk = await asClerk(browser, "fr");
    try {
      const region = await openRecord(clerk.page, ids.sourceOnlyRecord, "?formLang=fr");
      await expectInterfaceLanguage(clerk.page, "fr");
      await expect(region).toHaveAttribute("lang", "en");
      await expect(clerk.page.locator("[data-form-language-selector]")).toHaveCount(0);
      await expectTextLanguage(inRegion(clerk.page, "Visitor name"), "en");
    } finally {
      await close(clerk);
    }
  });

  test("a Spanish-source form viewed by a French user with only an English translation shows English, marked lang=en (AC-C14-10)", async ({ browser }) => {
    const clerk = await asClerk(browser, "fr");
    try {
      const region = await openRecord(clerk.page, ids.spanishRecord);
      await expect(region).toHaveAttribute("lang", "en");
      await expectTextLanguage(inRegion(clerk.page, "Name"), "en");
      const spanish = await openRecord(clerk.page, ids.spanishRecord, "?formLang=es");
      await expect(spanish).toHaveAttribute("lang", "es");
      await expectTextLanguage(inRegion(clerk.page, "Nombre"), "es");
      await expect(formRegion(clerk.page).getByText(`Nombre ${run}`, { exact: true })).toBeVisible();
    } finally {
      await close(clerk);
    }
  });

  test("form names outside the form region appear by the fallback chain with their own language, bidi-isolated (AC-C14-19)", async ({ browser }) => {
    const clerk = await asClerk(browser, "fr");
    try {
      const page = clerk.page;
      await openPage(page, "/app/forms");
      const translated = page.getByText(bilingualNameFr, { exact: true }).first();
      await expect(translated).toBeVisible();
      expect((await languageOf(translated)).lang).toBe("fr");
      // No French name: English (the Spanish form's English translation, the source-only form's source), marked and isolated.
      for (const name of [spanishNameEn, sourceOnlyName]) {
        const shown = page.getByText(name, { exact: true }).first();
        await expect(shown).toBeVisible();
        expect((await languageOf(shown)).lang).toBe("en");
        expect(await isBidiIsolated(shown)).toBe(true);
      }
      await expect(page.getByText(bilingualName, { exact: true })).toHaveCount(0);
      await expectNoEnglishInterfaceText(page, "forms catalog with translated form names");

      await openPage(page, `/app/records/${ids.bilingualRecord}`);
      await expect(page.getByText(bilingualNameFr, { exact: true }).first()).toBeVisible();
    } finally {
      await close(clerk);
    }
  });

  test("an Arabic form renders right-to-left: mirrored grid, Tab order equal to source order, isolated user values, axe clean (AC-C14-18)", async ({ browser }) => {
    test.setTimeout(240_000);
    const clerk = await asClerk(browser, "en");
    clerk.page.on("dialog", (dialog) => void dialog.accept());
    try {
      const page = clerk.page;
      const region = await openRecord(page, ids.bilingualRecord, "?formLang=ar", true);
      await expect(region).toHaveAttribute("dir", "rtl");
      await expect(region).toHaveAttribute("lang", "ar");
      // The interface stays left-to-right.
      await expectInterfaceLanguage(page, "en");
      // On the edit page a required label also holds the required marker, so match the label text as a substring.
      await expectTextLanguage(formRegion(page).getByText("الاسم الأول").first(), "ar", "rtl");
      // M1 (AC-C14-05): interface text the renderer places inside the Arabic region — the required marker, the dropdown placeholder —
      // carries the interface language (English here), not the form's.
      expect(await expectInterfaceTextMarkedInRegion(region, "en", "Arabic edit form"), "interface texts found in the Arabic form region").toBeGreaterThan(0);
      // The French-less label is translated into Arabic; the Arabic section title is shown.
      await expect(inRegion(page, "ملاحظات القضية")).toBeVisible();
      await expect(inRegion(page, "الهوية")).toBeVisible();

      // User values: inputs keep their own direction and the value as entered.
      const given = region.locator('[data-field-key="given_name"]').locator("input, textarea").first();
      await expect(given).toHaveValue("Zoë");
      await expect(given).toHaveAttribute("dir", "auto");

      // Mirrored grid: the first field of the row (column 1) is on the right.
      const first = await region.locator('[data-field-key="given_name"]').boundingBox();
      const second = await region.locator('[data-field-key="family_name"]').boundingBox();
      expect(first && second && first.x > second.x, "column 1 is right of column 2 in RTL").toBe(true);

      await expectTabOrderEqualsDomOrder(page, region, "Arabic form at 1440 px");
      await expectAxeClean(page, "Arabic RTL record edit at 1440 px");
      await expectNoHorizontalScroll(page, "Arabic RTL record edit at 1440 px");

      for (const viewport of [{ width: 320, height: 720 }, { width: 320, height: 256 }]) {
        await page.setViewportSize(viewport);
        await expect(region).toBeVisible();
        await expectAxeClean(page, `Arabic RTL record edit at ${viewport.width}x${viewport.height}`);
        await expectNoHorizontalScroll(page, `Arabic RTL record edit at ${viewport.width}x${viewport.height}`);
        await expectTabOrderEqualsDomOrder(page, region, `Arabic form at ${viewport.width}x${viewport.height}`);
      }

      // The read-only record view in Arabic.
      await page.setViewportSize({ width: 1440, height: 900 });
      const view = await openRecord(page, ids.bilingualRecord, "?formLang=ar");
      await expect(view).toHaveAttribute("dir", "rtl");
      const family = view.getByText(familyValue, { exact: true }).first();
      await expect(family).toBeVisible();
      expect(await isBidiIsolated(family)).toBe(true);
    } finally {
      await close(clerk);
    }
  });

  test("built-in validation messages and option labels come in the form display language (AC-C14-05, -23)", async ({ browser }) => {
    const clerk = await asClerk(browser, "en");
    clerk.page.on("dialog", (dialog) => void dialog.accept());
    try {
      const page = clerk.page;
      for (const [language, label, dir] of [["fr", "Prénom", "ltr"], ["ar", "الاسم الأول", "rtl"], ["en", "Given name", "ltr"]] as const) {
        const region = await openRecord(page, ids.bilingualRecord, `?formLang=${language}`, true);
        if (language !== "en") {
          expect(await expectInterfaceTextMarkedInRegion(region, "en", `${language} edit form`), `interface texts found in the ${language} form region`).toBeGreaterThan(0);
        }
        const given = region.locator('[data-field-key="given_name"]').locator("input, textarea").first();
        await given.fill("");
        await page.locator("main form button[type=submit]").first().click();
        const message = region.locator('[data-field-key="given_name"] [role=alert]').first();
        await expect(message).toHaveText(validationMessage(language, "required", { label }));
        expect(await languageOf(message)).toEqual({ lang: language, dir });
      }

      // Option labels of the dropdown, also where the list opens outside the form region, carry the form language.
      const region = await openRecord(page, ids.bilingualRecord, "?formLang=fr", true);
      await region.locator('[data-field-key="case_status"]').getByRole("combobox").first().click();
      for (const name of ["Ouvert", "Fermé"]) {
        const option = page.getByRole("option", { name, exact: true });
        await expect(option).toBeVisible();
        expect((await languageOf(option)).lang).toBe("fr");
      }
      await page.keyboard.press("Escape");
    } finally {
      await close(clerk);
    }
  });

  test("related-form list labels follow the chain in French: a translated label in French, an untranslated one in English marked lang=en (AC-C14-10)", async ({ browser }) => {
    test.setTimeout(300_000);
    const household = { parent: "", record: "" };
    const designer = await personaSession(browser, "designer");
    try {
      const clerkId = await userIdOf(designer.api, /Casey Clerk/);
      const child = await createMultilingualForm(designer.api, { name: `C14 Household member ${run}`, sourceLanguage: "en", title: "Household member", sectionTitle: "Member", fields: [{ key: "member_name", name: "Member name", type: "String" }] }, [clerkId]);
      const parent = await createMultilingualForm(
        designer.api,
        {
          name: `C14 Household ${run}`,
          sourceLanguage: "en",
          title: "Household",
          titleTranslations: { fr: "Ménage" },
          sectionTitle: "Household",
          sectionTranslations: { fr: "Ménage" },
          fields: [{ key: "household_name", name: "Household name", type: "String", translations: { fr: { label: "Nom du ménage" } } }],
          relatedLists: [
            { key: "household_members", name: `Members list ${run}`, childFormDefinitionId: child.formDefinitionId, label: "Members", translations: { fr: "Membres", ar: "الأعضاء" } },
            // No French translation: in French the label falls back to English, marked lang="en".
            { key: "household_visitors", name: `Visitors list ${run}`, childFormDefinitionId: child.formDefinitionId, label: "Visitors", translations: { ar: "الزوار" } },
          ],
        },
        [clerkId],
      );
      household.parent = parent.formDefinitionId;
    } finally {
      await designer.context.close();
    }

    const clerk = await asClerk(browser, "fr");
    try {
      household.record = await createRecord(clerk.api, household.parent, { household_name: `Famille ${run}` });
      const page = clerk.page;

      // Details: the list pointers inside the French form region.
      const region = await openRecord(page, household.record);
      await expectInterfaceLanguage(page, "fr");
      await expect(region).toHaveAttribute("lang", "fr");
      await expectTextLanguage(formRegion(page).getByText("Membres", { exact: true }).first(), "fr");
      await expectTextLanguage(formRegion(page).getByText("Visitors", { exact: true }).first(), "en");
      // The relationship's catalog names are not the labels of this version.
      await expect(page.getByText(`Members list ${run}`, { exact: true })).toHaveCount(0);
      await expect(page.getByText(`Visitors list ${run}`, { exact: true })).toHaveCount(0);

      // The Related section: each list title is the chain result, bidi-isolated with the language actually shown.
      await page.goto(`/app/records/${household.record}?tab=related`);
      const members = page.locator("main bdi").filter({ hasText: /^Membres$/ }).first();
      await expect(members).toBeVisible({ timeout: 60_000 });
      expect(await languageOf(members)).toEqual({ lang: "fr", dir: "ltr" });
      const visitors = page.locator("main bdi").filter({ hasText: /^Visitors$/ }).first();
      await expect(visitors).toBeVisible();
      expect(await languageOf(visitors)).toEqual({ lang: "en", dir: "ltr" });
      await expectNoEnglishInterfaceText(page, "related lists of a French form");
      await expectAxeClean(page, "related lists in French");

      // Arabic chosen for the form: both lists have Arabic labels, right-to-left.
      await page.goto(`/app/records/${household.record}?tab=related&formLang=ar`);
      const arabic = page.locator("main bdi").filter({ hasText: /^الزوار$/ }).first();
      await expect(arabic).toBeVisible({ timeout: 60_000 });
      expect(await languageOf(arabic)).toEqual({ lang: "ar", dir: "rtl" });
    } finally {
      await close(clerk);
    }
  });

  test("the Arabic form mirrors the computed inline spacing of the same form left-to-right, with no physical text alignment (AC-C14-18)", async ({ browser }) => {
    test.setTimeout(180_000);
    const clerk = await asClerk(browser, "en");
    clerk.page.on("dialog", (dialog) => void dialog.accept());
    try {
      const page = clerk.page;
      const ltr = await openRecord(page, ids.bilingualRecord, "?formLang=en", true);
      await expect(ltr).toHaveAttribute("dir", "ltr");
      await expect(ltr.locator('[data-field-key="given_name"] input').first()).toBeVisible();
      const left = await inlineSpacing(ltr);

      const rtl = await openRecord(page, ids.bilingualRecord, "?formLang=ar", true);
      await expect(rtl).toHaveAttribute("dir", "rtl");
      await expect(rtl.locator('[data-field-key="given_name"] input').first()).toBeVisible();
      const right = await inlineSpacing(rtl);

      // The left-to-right form has inline-start spacing to mirror (at least the required marker's margin-inline-start).
      expect(left.start.length, "asymmetric inline spacing found in the left-to-right form").toBeGreaterThan(0);
      // Mirrored: every inline-start spacing of the left-to-right form is an inline-start spacing (on the right) in the Arabic form,
      // and nothing ends up on the wrong side.
      expect(right.start, "inline-start spacing of the Arabic form (physical right)").toEqual(left.start);
      expect(right.end, "inline-end spacing of the Arabic form (physical left)").toEqual(left.end);
      expect(right.physicalAlignment, "physical text-align (left/right) in the Arabic form").toEqual([]);
      expect(left.physicalAlignment, "physical text-align (left/right) in the left-to-right form").toEqual([]);

      // The required marker itself: after the label text, i.e. on its left in Arabic, with its margin on the right side.
      const marker = rtl.locator('[data-field-key="given_name"] label span[aria-hidden="true"]').first();
      const placement = await marker.evaluate((element) => {
        // The label's own text (its first non-empty text node outside the marker and the screen-reader text), measured as a range.
        const walker = document.createTreeWalker(element.closest("label")!, NodeFilter.SHOW_TEXT);
        for (let node = walker.nextNode(); node; node = walker.nextNode()) {
          if (element.contains(node) || !(node.textContent ?? "").trim() || node.parentElement?.closest(".sr-only")) {
            continue;
          }
          const range = document.createRange();
          range.selectNodeContents(node);
          return { markerRight: element.getBoundingClientRect().right, textLeft: range.getBoundingClientRect().left };
        }
        return null;
      });
      expect(placement, "the Arabic label text was found").not.toBeNull();
      expect(placement!.markerRight, "the required marker sits at the inline end (to the left) of the Arabic label text").toBeLessThanOrEqual(placement!.textLeft + 1);
      const margins = await marker.evaluate((element) => ({ left: parseFloat(getComputedStyle(element).marginLeft), right: parseFloat(getComputedStyle(element).marginRight) }));
      expect(margins.right, "margin-inline-start is on the right in RTL").toBeGreaterThan(0);
      expect(margins.left).toBe(0);
    } finally {
      await close(clerk);
    }
  });
});
