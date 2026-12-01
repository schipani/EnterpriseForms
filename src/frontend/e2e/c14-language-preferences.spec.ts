import { expect, test, type Page } from "@playwright/test";
import { NATIVE_LANGUAGE_NAMES, SUPPORTED_LANGUAGES } from "../packages/i18n/src/language";
import { text } from "./c14-catalogs";
import { apiAs, expectAxeClean, expectInterfaceLanguage, expectNoEnglishInterfaceText, openPage, personaSession, setLanguagePreference, setOrganizationLanguage, signInAs, type Api } from "./c14-support";

/**
 * Phase C14 (AC-C14-01, -02, -05, -24, -26): the application interface language through the three preference modes — Explicit,
 * BrowserDefault and OrganizationDefault — resolved without reload, persisted across reloads, propagated to the user's other tabs
 * (BroadcastChannel) and to another device at its next focus; pre-sign-in pages follow the browser; a browser with no supported
 * language and every non-French preference render English; language pickers list the ten languages in catalog order by native name,
 * each marked with its own language.
 *
 * Isolated Testing stack only. The dev-seed organization is shared: every test restores the personas' language preference
 * (OrganizationDefault) and the organization default language (English) it changed, in `finally`.
 */

const FR = "fr";

/** The Language preference page (PG-007, `/app/user/language`): the mode radios carry the stable values of the API. */
async function chooseLanguageMode(page: Page, mode: "OrganizationDefault" | "BrowserDefault" | "Explicit", languageCode?: string): Promise<void> {
  await openPage(page, "/app/user/language");
  await page.locator(`main input[type="radio"][value="${mode}"]`).check();
  if (mode === "Explicit" && languageCode) {
    await chooseExplicitLanguage(page, languageCode);
  }
  const saved = page.waitForResponse((response) => response.url().includes("/api/v1/me/preferences") && response.request().method() === "PUT");
  await page.locator("main form button[type=submit]").first().click();
  expect((await saved).ok(), "preference save").toBe(true);
}

/** "My language": a radio group of the ten languages (value = language code) or a combobox of native names. */
async function chooseExplicitLanguage(page: Page, languageCode: string): Promise<void> {
  const radio = page.locator(`main input[type="radio"][value="${languageCode}"]`);
  if (await radio.count()) {
    await radio.check();
    return;
  }
  await page.getByRole("main").getByRole("combobox").last().click();
  await page.getByRole("option", { name: new RegExp(`^${NATIVE_LANGUAGE_NAMES[languageCode as keyof typeof NATIVE_LANGUAGE_NAMES]}`) }).click();
}

async function expectFrenchShell(page: Page): Promise<void> {
  await expectInterfaceLanguage(page, "fr");
  await expect(page.getByRole("link", { name: text("fr", "shell.nav.dashboard"), exact: true }).first()).toBeVisible();
}

async function expectEnglishShell(page: Page): Promise<void> {
  await expectInterfaceLanguage(page, "en");
  await expect(page.getByRole("link", { name: text("en", "shell.nav.dashboard"), exact: true }).first()).toBeVisible();
}

async function restore(api: Api | null): Promise<void> {
  if (api) {
    await setLanguagePreference(api, "OrganizationDefault").catch(() => undefined);
  }
}

test.describe("C14 interface language preference", () => {
  test("Explicit French from the Language page applies at once, survives a reload and a reset returns to English (AC-C14-01)", async ({ browser }) => {
    const clerk = await personaSession(browser, "clerk", { locale: "en-CA" });
    try {
      await setLanguagePreference(clerk.api, "OrganizationDefault");
      await clerk.page.goto("/app/dashboard");
      await expectEnglishShell(clerk.page);

      await chooseLanguageMode(clerk.page, "Explicit", FR);
      // No reload: the whole interface switches, including the shell and the Language page itself.
      await expectFrenchShell(clerk.page);
      await expectNoEnglishInterfaceText(clerk.page, "Language page after choosing French");
      await expectAxeClean(clerk.page, "Language page in French");

      await clerk.page.reload();
      await expectFrenchShell(clerk.page);
      await expect(clerk.page.locator('main input[type="radio"][value="Explicit"]')).toBeChecked();
      await clerk.page.goto("/app/records");
      await expectFrenchShell(clerk.page);
      await expectNoEnglishInterfaceText(clerk.page, "My records after reload");

      await chooseLanguageMode(clerk.page, "OrganizationDefault");
      await expectEnglishShell(clerk.page);
    } finally {
      await restore(clerk.api);
      await clerk.context.close();
    }
  });

  test("every language picker lists the ten languages in catalog order by native name, each in its own language (AC-C14-26)", async ({ browser }) => {
    const clerk = await personaSession(browser, "clerk");
    try {
      await openPage(clerk.page, "/app/user/language");
      await clerk.page.locator('main input[type="radio"][value="Explicit"]').check();
      const values = (await clerk.page.locator("main input[type=radio]").evaluateAll((inputs) => inputs.map((input) => (input as HTMLInputElement).value))).filter((value) => !["OrganizationDefault", "BrowserDefault", "Explicit"].includes(value));
      if (values.length > 0) {
        expect(values).toEqual([...SUPPORTED_LANGUAGES]);
        for (const code of SUPPORTED_LANGUAGES) {
          const label = clerk.page.locator(`label[for="${await clerk.page.locator(`main input[type=radio][value="${code}"]`).getAttribute("id")}"]`);
          const named = label.locator(`[lang="${code}"]`).first();
          await expect(named).toContainText(NATIVE_LANGUAGE_NAMES[code]);
          await expect(named).toHaveAttribute("dir", code === "ar" ? "rtl" : "ltr");
        }
      } else {
        await clerk.page.getByRole("main").getByRole("combobox").last().click();
        const names = await clerk.page.getByRole("option").allTextContents();
        expect(names.map((name) => SUPPORTED_LANGUAGES.findIndex((code) => name.startsWith(NATIVE_LANGUAGE_NAMES[code])))).toEqual(SUPPORTED_LANGUAGES.map((_, index) => index));
        for (const code of SUPPORTED_LANGUAGES) {
          await expect(clerk.page.getByRole("option").locator(`[lang="${code}"]`).first()).toBeVisible();
        }
        await clerk.page.keyboard.press("Escape");
      }
    } finally {
      await clerk.context.close();
    }
  });

  test("a preference for one of the eight other languages renders the English interface (I-C14-2)", async ({ browser }) => {
    const clerk = await personaSession(browser, "clerk", { locale: "fr-CA" });
    try {
      for (const code of ["es", "ar", "zh-Hans"]) {
        await setLanguagePreference(clerk.api, "Explicit", code);
        await clerk.page.goto("/app/dashboard");
        await expectEnglishShell(clerk.page);
      }
    } finally {
      await restore(clerk.api);
      await clerk.context.close();
    }
  });

  test("BrowserDefault follows the browser: fr-CA renders French, a browser with no supported language renders English (AC-C14-01, -24)", async ({ browser }) => {
    const french = await personaSession(browser, "reader", { locale: "fr-CA" });
    try {
      await setLanguagePreference(french.api, "BrowserDefault");
      await french.page.goto("/app/dashboard");
      await expectFrenchShell(french.page);

      // The same person in a Japanese-only browser (another device): no supported language → English.
      const japanese = await personaSession(browser, "reader", { locale: "ja-JP" });
      try {
        await japanese.page.goto("/app/dashboard");
        await expectEnglishShell(japanese.page);
      } finally {
        await japanese.context.close();
      }

      // OrganizationDefault ignores the browser: the organization's English wins over the French browser.
      await setLanguagePreference(french.api, "OrganizationDefault");
      await french.page.goto("/app/dashboard");
      await expectEnglishShell(french.page);
    } finally {
      await restore(french.api);
      await french.context.close();
    }
  });

  test("pre-sign-in pages follow the browser: French for fr-CA, English for ja-JP and for an empty language list (AC-C14-01, -24)", async ({ browser }) => {
    for (const [locale, expected] of [["fr-CA", "fr"], ["fr-FR", "fr"], ["ja-JP", "en"]] as const) {
      const context = await browser.newContext({ locale });
      const page = await context.newPage();
      await page.goto("/login");
      await expect(page.getByRole("button", { name: /\(clerk\)$/ })).toBeVisible();
      await expectInterfaceLanguage(page, expected);
      if (expected === "fr") {
        await expectNoEnglishInterfaceText(page, `login ${locale}`);
        await expectAxeClean(page, `login ${locale}`);
      }
      await context.close();
    }
    const empty = await browser.newContext({ locale: "en-CA" });
    await empty.addInitScript(() => {
      Object.defineProperty(navigator, "languages", { get: () => [] });
      Object.defineProperty(navigator, "language", { get: () => "" });
    });
    const page = await empty.newPage();
    await page.goto("/login");
    await expect(page.getByRole("button", { name: /\(clerk\)$/ })).toBeVisible();
    await expectInterfaceLanguage(page, "en");
    await empty.close();
  });

  test("OrganizationDefault resolves the organization's language; an Explicit choice is never overwritten (AC-C14-01, -25)", async ({ browser }) => {
    const owner = await personaSession(browser, "owner");
    const clerk = await personaSession(browser, "clerk", { locale: "en-CA" });
    try {
      await setLanguagePreference(clerk.api, "OrganizationDefault");
      await setOrganizationLanguage(owner.api, "fr");
      await clerk.page.goto("/app/dashboard");
      await expectFrenchShell(clerk.page);
      await expectNoEnglishInterfaceText(clerk.page, "dashboard with organization French");

      // Explicit English stays English under a French organization.
      await setLanguagePreference(clerk.api, "Explicit", "en");
      await clerk.page.goto("/app/dashboard");
      await expectEnglishShell(clerk.page);

      // Back to OrganizationDefault: French again; the organization going back to English re-resolves on the next load.
      await setLanguagePreference(clerk.api, "OrganizationDefault");
      await clerk.page.goto("/app/dashboard");
      await expectFrenchShell(clerk.page);
      await setOrganizationLanguage(owner.api, "en");
      await clerk.page.goto("/app/dashboard");
      await expectEnglishShell(clerk.page);
    } finally {
      await setOrganizationLanguage(owner.api, "en").catch(() => undefined);
      await restore(clerk.api);
      await clerk.context.close();
      await owner.context.close();
    }
  });

  test("a change in one tab reaches the user's other open tab without reload, and another device at its next focus (AC-C14-02)", async ({ browser }) => {
    test.setTimeout(240_000);
    const clerk = await personaSession(browser, "clerk", { locale: "en-CA" });
    const other = await clerk.context.newPage();
    const device = await personaSession(browser, "clerk", { locale: "en-CA" });
    try {
      await setLanguagePreference(clerk.api, "OrganizationDefault");
      await other.goto("/app/records");
      await expectEnglishShell(other);
      await device.page.goto("/app/records");
      await expectEnglishShell(device.page);
      const reloads: string[] = [];
      other.on("framenavigated", (frame) => {
        if (frame === other.mainFrame()) {
          reloads.push(frame.url());
        }
      });

      await chooseLanguageMode(clerk.page, "Explicit", FR);
      await expectFrenchShell(clerk.page);
      // The other tab of the same browser: the BroadcastChannel message (organization id + revision only) triggers a refetch.
      await expect(other.locator("html")).toHaveAttribute("lang", "fr", { timeout: 10_000 });
      await expect(other.getByRole("link", { name: text("fr", "shell.nav.dashboard"), exact: true }).first()).toBeVisible();
      expect(reloads, "the other tab was not reloaded").toEqual([]);

      // Another device (separate browser and session): picks the change up when it regains focus once its preferences are stale
      // (FormattingSync: staleTime 60 s, refetchOnWindowFocus), so focus is signalled repeatedly for up to 90 s.
      await device.page.bringToFront();
      await expect
        .poll(
          async () => {
            // TanStack Query v5's focusManager listens for `visibilitychange` on window (not document, not `focus`); a real tab
            // switch fires it on document and it bubbles to window. Dispatch it bubbling, as the browser does.
            await device.page.evaluate(() => {
              document.dispatchEvent(new Event("visibilitychange", { bubbles: true }));
            });
            return device.page.locator("html").getAttribute("lang");
          },
          { timeout: 90_000, intervals: [5_000] },
        )
        .toBe("fr");

      // And back: the other tab follows the reset too.
      await chooseLanguageMode(clerk.page, "OrganizationDefault");
      await expect(other.locator("html")).toHaveAttribute("lang", "en", { timeout: 10_000 });
    } finally {
      await restore(clerk.api);
      await device.context.close();
      await clerk.context.close();
    }
  });

  test("signing in again keeps the saved language (persistence across sessions)", async ({ browser }) => {
    const context = await browser.newContext({ locale: "en-CA", viewport: { width: 1440, height: 900 } });
    const page = await context.newPage();
    let api: Api | null = null;
    try {
      await signInAs(page, "reader");
      api = await apiAs(page);
      await setLanguagePreference(api, "Explicit", FR);
      await context.clearCookies();
      await signInAs(page, "reader");
      await expectFrenchShell(page);
      api = await apiAs(page);
    } finally {
      await restore(api);
      await context.close();
    }
  });
});
