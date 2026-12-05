import { expect, test, type Browser, type Page } from "@playwright/test";
import { VIEWPORTS, expectInterfaceLanguage, expectPageAt, openPage, personaSession, setLanguagePreference, tabTo, type PersonaSession } from "./c14-support";
import { text } from "./c14-catalogs";
import { CATALOGUES_PATH, DEPENDENCIES_LISTS_PATH, DEPENDENCIES_REGION_PATH, DEPENDENCIES_SUBDIVISION_PATH, SECTION_OF, cardOf, workspaceOf } from "./c14b-support";

/**
 * Phase C14b accessibility matrix (AC-C14b-21, -22; WP-0 §3.11, §11): PG-043 regional settings, PG-044 catalogues and availability
 * and PG-045 catalogue dependencies, in English AND French, at 1440 / 768 / 320 px and the 200% (720 px) and 400% (320 x 256 px)
 * zoom equivalents — each with `<html lang>` (and no catalog text of the other language), axe-core WCAG 2.0/2.1/2.2 A and AA, no
 * horizontal page scroll and no clipped or overlapping text (the C14 `expectPageAt` check). Keyboard: a catalogue picker opens and
 * closes with the keyboard and focus returns to it; bulk selection by keyboard is exercised in `c14b-catalogues-admin.spec.ts`.
 *
 * PG-044 is the workspace of BL-UX-02: its sidebar sections Countries, Languages and Provinces and Territories are each a case.
 *
 * One test per page and language (a failure of one never hides another). The owner's language preference is restored to
 * OrganizationDefault in `finally`. Isolated Testing stack only.
 */

type Language = "en" | "fr";

type PageCase = { label: string; path: string; ready: (page: Page, language: Language) => Promise<void> };

const settleCards = async (page: Page, types: Array<Parameters<typeof cardOf>[1]>) => {
  for (const type of types) {
    await expect(cardOf(page, type)).toBeVisible({ timeout: 60_000 });
  }
  await expect(page.locator('main [aria-busy="true"]')).toHaveCount(0, { timeout: 30_000 });
};

const PAGES: PageCase[] = [
  {
    label: "PG-043 regional settings",
    path: "/app/organization/regional",
    ready: async (page) => {
      await expect(page.getByTestId("preview-zone")).toBeVisible({ timeout: 60_000 });
    },
  },
  ...(
    [
      ["Countries", "COUNTRY"],
      ["Languages", "LANGUAGE"],
      ["Provinces and Territories", "ADMINISTRATIVE_DIVISION"],
    ] as const
  ).map(
    ([title, type]): PageCase => ({
      label: `PG-044 catalogues and availability, ${title}`,
      path: `${CATALOGUES_PATH}/${SECTION_OF[type]}`,
      ready: async (page) => {
        await expect(workspaceOf(page, type)).toBeVisible({ timeout: 60_000 });
        await expect(workspaceOf(page, type).locator('[data-testid="catalog-entry"]').first()).toBeVisible({ timeout: 60_000 });
        await expect(page.locator('main [aria-busy="true"]')).toHaveCount(0, { timeout: 30_000 });
      },
    }),
  ),
  {
    label: "PG-045 catalogue dependencies, countries by region",
    path: DEPENDENCIES_REGION_PATH,
    ready: async (page) => {
      await settleCards(page, ["COUNTRY"]);
    },
  },
  {
    label: "PG-045 catalogue dependencies, provinces, territories and states by country",
    path: DEPENDENCIES_SUBDIVISION_PATH,
    ready: async (page, language) => {
      await settleCards(page, ["ADMINISTRATIVE_DIVISION"]);
      // Show the list too: a country's divisions, so the matrix covers entries and not only the prompt.
      const country = page.getByRole("combobox", { name: new RegExp(text(language, "organizations.catalogs.filter.country")) });
      await country.click();
      // Keyboard selection: at the 200% and 400% zoom sizes the listbox can extend past the viewport top, where a pointer click cannot reach.
      await page.keyboard.type("Canada");
      await page.keyboard.press("Enter");
      await expect(cardOf(page, "ADMINISTRATIVE_DIVISION").locator('[data-testid="catalog-entry"]').first()).toBeVisible({ timeout: 60_000 });
    },
  },
  {
    label: "PG-045 catalogue dependencies, organization dependent lists",
    path: DEPENDENCIES_LISTS_PATH,
    ready: async (page) => {
      await expect(page.getByTestId("list-dependency-editor")).toBeVisible({ timeout: 60_000 });
      await expect(page.locator('main [aria-busy="true"]')).toHaveCount(0, { timeout: 30_000 });
    },
  },
];

async function asOwner(browser: Browser, language: Language, body: (session: PersonaSession) => Promise<void>): Promise<void> {
  const session = await personaSession(browser, "owner", { locale: "en-CA" });
  try {
    await setLanguagePreference(session.api, language === "fr" ? "Explicit" : "OrganizationDefault", language === "fr" ? "fr" : null);
    await body(session);
  } finally {
    await setLanguagePreference(session.api, "OrganizationDefault").catch(() => undefined);
    await session.context.close();
  }
}

for (const language of ["en", "fr"] as const) {
  for (const pageCase of PAGES) {
    test(`${pageCase.label} (${language}) passes axe, has the right lang and does not overflow or clip at every size (AC-C14b-21)`, async ({ browser }) => {
      await asOwner(browser, language, async ({ page }) => {
        for (const viewport of VIEWPORTS) {
          await page.setViewportSize({ width: viewport.width, height: viewport.height });
          await openPage(page, pageCase.path);
          await pageCase.ready(page, language);
          await expectInterfaceLanguage(page, language);
          await expectPageAt(page, language, `${pageCase.label} (${language}) @ ${viewport.name}`);
        }
      });
    });
  }
}

test("a catalogue picker opens and closes with the keyboard and focus returns to it (PG-043; AC-C14b-21)", async ({ browser }) => {
  await asOwner(browser, "en", async ({ page }) => {
    await openPage(page, "/app/organization/regional");
    const picker = page.getByRole("combobox", { name: /Default time zone/ }).first();
    await expect(picker).toBeVisible({ timeout: 60_000 });
    await tabTo(page, picker);
    await page.keyboard.press("Enter");
    await expect(page.getByRole("listbox")).toBeVisible();
    await page.keyboard.press("Escape");
    await expect(page.getByRole("listbox")).toHaveCount(0);
    await expect(picker).toBeFocused();
  });
});

test("the catalogue switches carry the option's name, the state in words, and the section has its own refresh (AC-C14b-21; BL-UX-02)", async ({ browser }) => {
  await asOwner(browser, "en", async ({ page }) => {
    await openPage(page, `${CATALOGUES_PATH}/${SECTION_OF.LANGUAGE}`);
    const section = workspaceOf(page, "LANGUAGE");
    await expect(section.locator('[data-testid="catalog-entry"]').first()).toBeVisible({ timeout: 60_000 });
    const first = section.locator('[data-testid="catalog-entry"]').first();
    await expect(first.getByRole("switch")).toHaveAccessibleName(/.+/);
    // The state is never conveyed by the switch alone: it is also written beside it.
    await expect(first).toContainText(/Enabled|Disabled|Awaiting enablement/);
    // The section refreshes on its own and keeps its content.
    const refresh = page.getByRole("button", { name: text("en", "organizations.catalogs.card.refresh", { title: text("en", "organizations.catalogs.section.languages") }) });
    await refresh.click();
    await expect(section.locator('[data-testid="catalog-entry"]').first()).toBeVisible();
  });
});
