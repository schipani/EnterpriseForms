import { expect, test, type Browser, type Page } from "@playwright/test";
import type { Persona } from "./support";
import { frenchFor, frenchForTemplate, hasMessage, messagePattern, text } from "./c14-catalogs";
import {
  VIEWPORTS,
  choose,
  createMultilingualForm,
  createRecord,
  expectAxeClean,
  expectInterfaceLanguage,
  expectNoEnglishInterfaceText,
  expectNoFrenchInterfaceText,
  expectPageAt,
  formRegion,
  openPage,
  openRecord,
  personaSession,
  run,
  setLanguagePreference,
  tabTo,
  userIdOf,
  type Json,
  type PersonaSession,
} from "./c14-support";

/**
 * Phase C14 French web application (AC-C14-01, -03, -04, -06, -15; WP-0 §3.8/§11): with an Explicit French preference EVERY
 * migrated page renders French — `<html lang="fr">`, no English catalog text left, accessible names in French — and passes axe
 * (WCAG 2.2 AA) with no horizontal scrolling and no clipped or overlapping text, at 1440/768/320 px and at the 200% (720 px) and
 * 400% (320 x 256 px) zoom equivalents (`VIEWPORTS`). One test per page (a failure of one page never hides another). English
 * (AC-C14-15, C14 final closure): the SAME page list at the same sizes with the same checks — `<html lang="en">`, no French catalog
 * text left (the mirror of the French scan), axe, overflow, clipping — so every page the French matrix covers is also covered in
 * English; the existing English specs (pb14, c10–c13) remain the English regression. Keyboard operation and focus of a dialog, and a
 * server refusal rendered from its code and reason, are checked in French; PG-036 and the form-language selector are operated by
 * keyboard in English.
 *
 * Setup (once per worker, on first use): the designer publishes one synthetic form with French translations and a French form
 * name; the clerk creates a record. Every persona's language preference is restored to OrganizationDefault in `finally`.
 * Pages not covered here: team details and an incident's or audit event's details (need extra data), the audit explorer with
 * content (needs a Security Auditor appointment; its French refusal state is covered).
 */

const formName = `C14 Pages ${run}`;
const ids = { form: "", record: "" };
let setup: Promise<void> | null = null;

/** The synthetic form and record, created on first use (Playwright restarts a worker after a failure; this then runs again). */
function ensureSetup(browser: Browser): Promise<void> {
  setup ??= (async () => {
    const designer = await personaSession(browser, "designer");
    try {
      const clerkId = await userIdOf(designer.api, /Casey Clerk/);
      ids.form = (
        await createMultilingualForm(
          designer.api,
          {
            name: formName,
            sourceLanguage: "en",
            title: "Pages",
            titleTranslations: { fr: "Pages" },
            sectionTitle: "Case",
            sectionTranslations: { fr: "Dossier" },
            nameTranslations: { fr: `C14 Pages FR ${run}` },
            fields: [
              { key: "subject_line", name: "Subject", type: "String", required: true, translations: { fr: { label: "Objet" } } },
              { key: "case_reference", name: "Case reference", type: "String", translations: { fr: { label: "Référence du dossier" } } },
              { key: "hearing_date", name: "Hearing date", type: "Date", translations: { fr: { label: "Date d'audience" } } },
            ],
          },
          [clerkId],
        )
      ).formDefinitionId;
    } finally {
      await designer.context.close();
    }
    const clerk = await personaSession(browser, "clerk");
    try {
      ids.record = await createRecord(clerk.api, ids.form, { subject_line: `C14 pages ${run}`, case_reference: `REF-${run}`, hearing_date: "2026-03-09" });
    } finally {
      await clerk.context.close();
    }
  })();
  return setup;
}

async function inLanguage(browser: Browser, persona: Persona, language: "en" | "fr", body: (session: PersonaSession) => Promise<void>): Promise<void> {
  const session = await personaSession(browser, persona, { locale: "en-CA" });
  try {
    await setLanguagePreference(session.api, language === "fr" ? "Explicit" : "OrganizationDefault", language === "fr" ? "fr" : null);
    await body(session);
  } finally {
    await setLanguagePreference(session.api, "OrganizationDefault").catch(() => undefined);
    await session.context.close();
  }
}

const inFrench = (browser: Browser, persona: Persona, body: (session: PersonaSession) => Promise<void>) => inLanguage(browser, persona, "fr", body);

type Language = "en" | "fr";

/** All five sizes with every check (language, no other-language catalog text, axe, overflow, clipping), in the given language. */
async function fullMatrix(page: Page, path: string, label: string, language: Language, prepare?: (page: Page, language: Language) => Promise<void>): Promise<void> {
  for (const viewport of VIEWPORTS) {
    await page.setViewportSize({ width: viewport.width, height: viewport.height });
    await openPage(page, path);
    if (prepare) {
      await prepare(page, language);
    }
    await expectPageAt(page, language, `${label} (${language}) @ ${viewport.name}`);
  }
  await page.setViewportSize({ width: 1440, height: 900 });
}

const waitForFormRegion = async (page: Page) => {
  await expect(page.locator("[data-form-language]").first()).toBeVisible({ timeout: 60_000 });
};

type PageCase = { persona: Persona; label: string; path: () => string; prepare?: (page: Page, language: Language) => Promise<void> };

/** Every migrated web page (Phase C14 §10 lanes L-WEB-1…3, L-PG036 and the shell), by the persona that can open it. */
const PAGES: PageCase[] = [
  // Clerk: dashboard, records, record workspace and its tabs, sharing, search, data movement, personal pages.
  { persona: "clerk", label: "dashboard", path: () => "/app/dashboard" },
  { persona: "clerk", label: "My Records", path: () => "/app/records" },
  { persona: "clerk", label: "record details", path: () => `/app/records/${ids.record}`, prepare: waitForFormRegion },
  { persona: "clerk", label: "record edit", path: () => `/app/records/${ids.record}/edit`, prepare: waitForFormRegion },
  { persona: "clerk", label: "new record", path: () => `/app/forms/${ids.form}/records/new`, prepare: waitForFormRegion },
  { persona: "clerk", label: "record sharing and access tab", path: () => `/app/records/${ids.record}?tab=sharing` },
  {
    persona: "clerk",
    label: "record history tab",
    path: () => `/app/records/${ids.record}?tab=history`,
    // AC-C14-06: change kinds are rendered from codes, in the interface language.
    prepare: async (page, language) => {
      await expect(page.getByText(text(language, "history.changeKind.Created")).first()).toBeVisible();
    },
  },
  { persona: "clerk", label: "record activity tab", path: () => `/app/records/${ids.record}?tab=activity` },
  { persona: "clerk", label: "record sharing page", path: () => `/app/records/${ids.record}/sharing` },
  { persona: "clerk", label: "records search", path: () => `/app/records?form=${ids.form}` },
  { persona: "clerk", label: "forms catalog", path: () => "/app/forms" },
  { persona: "clerk", label: "export builder", path: () => "/app/exports/new" },
  { persona: "clerk", label: "import center", path: () => "/app/imports/new" },
  { persona: "clerk", label: "My jobs", path: () => "/app/jobs" },
  { persona: "clerk", label: "upload center", path: () => "/app/uploads" },
  { persona: "clerk", label: "notifications", path: () => "/app/notifications" },
  { persona: "clerk", label: "my access", path: () => "/app/me/access" },
  { persona: "clerk", label: "access requests", path: () => "/app/access-requests" },
  { persona: "clerk", label: "My activity", path: () => "/app/activity" },
  { persona: "clerk", label: "welcome", path: () => "/app/welcome" },
  { persona: "clerk", label: "My profile", path: () => "/app/user" },
  { persona: "clerk", label: "regional preferences", path: () => "/app/user/regional" },
  { persona: "clerk", label: "Language preference", path: () => "/app/user/language" },
  { persona: "clerk", label: "text size", path: () => "/app/user/text-size" },
  { persona: "clerk", label: "no permission", path: () => "/app/no-permission" },
  // Designer: the designer, a new form and PG-036 (also covered in c14-pg036-translations.spec.ts).
  { persona: "designer", label: "designer", path: () => `/app/forms/${ids.form}/design` },
  { persona: "designer", label: "new form", path: () => "/app/forms/new" },
  { persona: "designer", label: "form translations (PG-036)", path: () => `/app/forms/${ids.form}/translations` },
  // Owner: organization administration.
  { persona: "owner", label: "organization overview", path: () => "/app/organization" },
  { persona: "owner", label: "People", path: () => "/app/organization/users" },
  { persona: "owner", label: "teams", path: () => "/app/organization/teams" },
  { persona: "owner", label: "organization regional settings", path: () => "/app/organization/regional" },
  { persona: "owner", label: "organization language", path: () => "/app/organization/language" },
  { persona: "owner", label: "organization text size", path: () => "/app/organization/text-size" },
  { persona: "owner", label: "branding", path: () => "/app/organization/branding" },
  { persona: "owner", label: "data protection", path: () => "/app/organization/data-protection" },
  { persona: "owner", label: "security administrators", path: () => "/app/organization/security-administrators" },
  { persona: "owner", label: "search approvals", path: () => "/app/organization/search-approvals" },
  // Security Administrator: security home, incidents, audit (its refusal without the Security Auditor role) and commands.
  { persona: "security", label: "security home", path: () => "/app/security" },
  { persona: "security", label: "security incidents", path: () => "/app/security/incidents" },
  { persona: "security", label: "audit explorer (no Security Auditor role)", path: () => "/app/security/audit" },
  { persona: "security", label: "security command timeline", path: () => "/app/security/audit/commands" },
];

/**
 * Expected run time (one worker, as configured): about 45 s per page and language (sign-in, five sizes of load + axe + scans),
 * so ≈ 43 pages × 2 languages × 45 s ≈ 65 min, plus the five focused tests ≈ 4 min: ≈ 70 min. Run one language with
 * `--grep " in French at "` or `--grep " in English at "`.
 */
for (const [language, name] of [["fr", "French"], ["en", "English"]] as const) {
  test.describe(`C14 ${name} web application pages: every page at every size`, () => {
    for (const item of PAGES) {
      test(`${item.label} in ${name} at 1440/768/320 px and 200%/400% zoom (axe, overflow, clipping, no ${language === "fr" ? "English" : "French"})`, async ({ browser }) => {
        test.setTimeout(300_000);
        await ensureSetup(browser);
        await inLanguage(browser, item.persona, language, async ({ page }) => fullMatrix(page, item.path(), item.label, language, item.prepare));
      });
    }
  });
}

test.describe("C14 English web application: keyboard operation of PG-036 and the form-language selector (AC-C14-15)", () => {
  test("PG-036 in English: Tab reaches the target language, the keyboard chooses French and a translation is typed", async ({ browser }) => {
    test.setTimeout(180_000);
    await ensureSetup(browser);
    await inLanguage(browser, "designer", "en", async ({ page }) => {
      await openPage(page, `/app/forms/${ids.form}/translations`);
      await expectInterfaceLanguage(page, "en");
      const target = page.getByLabel(text("en", "translationEditor.language.target"), { exact: true });
      await page.locator("main").focus().catch(() => undefined);
      await tabTo(page, target, 200);
      await expect(target).toBeFocused();
      // Choose French with the keyboard only: a native select takes typed letters; a combobox opens with Enter and takes arrows + Enter.
      if ((await target.evaluate((element) => element.tagName)) === "SELECT") {
        await page.keyboard.type("Fr");
        await expect(target).toHaveValue("fr");
      } else {
        await page.keyboard.press("Enter");
        const french = page.getByRole("option", { name: /^Français/ }).first();
        await expect(french).toBeVisible();
        for (let i = 0; i < 12 && !(await french.evaluate((element) => element.hasAttribute("data-highlighted") || element === document.activeElement)); i++) {
          await page.keyboard.press("ArrowDown");
        }
        await page.keyboard.press("Enter");
        await expect(target).toContainText("Français");
      }
      // A translation input is reached by Tab and takes typed text (nothing is saved).
      const input = page.locator("li[data-translation-row]").first().getByRole("textbox").first();
      await tabTo(page, input, 200);
      await page.keyboard.press("Control+A");
      await page.keyboard.type("Pages");
      await expect(input).toHaveValue("Pages");
      await expectNoFrenchInterfaceText(page, "PG-036 in English after keyboard editing");
      await expectAxeClean(page, "PG-036 in English after keyboard editing");
    });
  });

  test("the form-language selector in English: Tab reaches it, an arrow key switches the form to French, the URL keeps it", async ({ browser }) => {
    test.setTimeout(180_000);
    await ensureSetup(browser);
    await inLanguage(browser, "clerk", "en", async ({ page }) => {
      const region = await openRecord(page, ids.record);
      await expectInterfaceLanguage(page, "en");
      await expect(region).toHaveAttribute("lang", "en");
      // The shared Select (combobox): Enter opens the list on the current language, ArrowDown moves to French, Enter chooses it.
      const select = page.locator("[data-form-language-selector]").getByRole("combobox").first();
      await page.locator("main").focus().catch(() => undefined);
      await tabTo(page, select);
      await expect(select).toBeFocused();
      await page.keyboard.press("Enter");
      await expect(page.getByRole("option", { name: "English" })).toBeFocused();
      await page.keyboard.press("ArrowDown");
      await page.keyboard.press("Enter");
      await expect(select).toHaveText(/Français/);
      await expect(formRegion(page)).toHaveAttribute("lang", "fr");
      await expect(page).toHaveURL(/[?&]formLang=fr(&|$)/);
      await expect(formRegion(page).getByText("Objet").first()).toBeVisible();
      // The interface around the French form stays English.
      await expectInterfaceLanguage(page, "en");
      await expectNoFrenchInterfaceText(page, "record with a French form under the English interface");
      await choose(page, select, { value: "en", name: /^English/ });
      await expect(formRegion(page)).toHaveAttribute("lang", "en");
    });
  });
});

test.describe("C14 French web application: names, dialogs and refusals", () => {
  test("accessible names of the shell are French: skip link, primary navigation, account menu and its items (AC-C14-01)", async ({ browser }) => {
    await ensureSetup(browser);
    await inFrench(browser, "clerk", async ({ page }) => {
      await openPage(page, "/app/dashboard");
      await expect(async () => {
        if (await page.evaluate(() => document.activeElement === document.body || document.activeElement === null)) {
          await page.keyboard.press("Tab");
        }
        await expect(page.locator(":focus")).toHaveText(text("fr", "shell.link.skipToMain"), { timeout: 1_000 });
      }).toPass({ timeout: 15_000 });
      await expect(page.getByRole("navigation", { name: text("fr", "shell.nav.primary") })).toBeVisible();
      const account = page.getByRole("button", { name: messagePattern("fr", "shell.menu.account") });
      await account.click();
      for (const key of ["shell.menu.profile", "shell.menu.preferences", "shell.menu.jobs", "shell.menu.signOut"]) {
        await expect(page.getByRole("menuitem", { name: text("fr", key) })).toBeVisible();
      }
      await expectAxeClean(page, "account menu in French", '[role="menu"]');
      await page.keyboard.press("Escape");
      await expect(account).toBeFocused();
    });
  });

  test("a dialog in French: opened by keyboard, focus trapped, French validation, Escape returns focus to its opener (AC-C14-15)", async ({ browser }) => {
    test.setTimeout(180_000);
    await ensureSetup(browser);
    await inFrench(browser, "designer", async ({ page }) => {
      await openPage(page, `/app/forms/${ids.form}/design`);
      const opener = page.getByRole("button", { name: frenchForTemplate(/^Edit name of \{\w+\}$/) }).first();
      await opener.focus();
      await page.keyboard.press("Enter");
      const dialog = page.getByRole("dialog", { name: frenchFor("Rename form") });
      await expect(dialog).toBeVisible();
      await expectNoEnglishInterfaceText(page, "rename dialog", dialog);
      await expectAxeClean(page, "rename dialog in French", '[role="dialog"]');
      for (let i = 0; i < 15; i++) {
        await page.keyboard.press("Tab");
        expect(await page.evaluate(() => document.activeElement?.closest("[role=dialog]") !== null), "focus stays in the dialog").toBe(true);
      }
      await dialog.getByRole("textbox").first().fill("");
      await dialog.getByRole("button", { name: frenchFor("Save name") }).click();
      await expect(dialog.getByText(frenchFor("Enter a form name."))).toBeVisible();
      await page.keyboard.press("Escape");
      await expect(dialog).toBeHidden();
      await expect(opener).toBeFocused();
    });
  });

  test("a server refusal is shown in French from its code and reason, never by its English detail (AC-C14-04)", async ({ browser }) => {
    test.setTimeout(180_000);
    await ensureSetup(browser);
    await inFrench(browser, "designer", async ({ page, api }) => {
      await openPage(page, `/app/forms/${ids.form}/design`);
      // An unsaved change in this tab (keyboard reorder of the first tile)…
      const tile = page.locator("button[aria-keyshortcuts]").first();
      await tile.focus();
      await page.keyboard.press("Alt+ArrowDown");
      // …while the draft is saved elsewhere (the same layout, through the API): this tab's save is now stale.
      const detail = await api.get(`/api/v1/form-definitions/${ids.form}`);
      const draft = detail["draft"] as Json | null;
      const layoutJson = (draft?.["layoutJson"] ?? (detail["currentVersion"] as Json)["layoutJson"]) as string;
      await api.put(`/api/v1/form-definitions/${ids.form}/draft`, { expectedDraftRevision: draft ? Number(draft["draftRevision"]) : 0, layoutJson });

      const refused = page.waitForResponse((response) => response.url().endsWith(`/api/v1/form-definitions/${ids.form}/draft`) && response.request().method() === "PUT");
      await page.getByRole("button", { name: frenchFor("Save draft") }).first().click();
      const response = await refused;
      expect(response.status(), "the stale save is refused").toBeGreaterThanOrEqual(400);
      const problem = (await response.json()) as { title?: string; detail?: string; reason?: string; reason_parameters?: Record<string, string | number> };
      const code = problem.title ?? "";
      expect(code, "Problem Details title is a stable code").toMatch(/^[A-Z0-9_]+$/);

      const shown = page.locator("main [role=alert], main [role=status]").filter({ hasNotText: /^\s*$/ }).first();
      await expect(shown).toBeVisible();
      // AC-C14-03: every code is catalogued, so its French title is shown and the server's English detail never is.
      expect(hasMessage("fr", `errors.code.${code}`), `errors.code.${code} is catalogued`).toBe(true);
      await expect(page.getByText(text("fr", `errors.code.${code}`)).first()).toBeVisible();
      await expect(page.getByText(text("en", `errors.code.${code}`), { exact: true })).toHaveCount(0);
      if (problem.reason) {
        expect(hasMessage("fr", `errors.reason.${code}.${problem.reason}`), `reason ${code}.${problem.reason} is catalogued`).toBe(true);
        await expect(page.getByText(text("fr", `errors.reason.${code}.${problem.reason}`, problem.reason_parameters ?? {})).first()).toBeVisible();
      }
      if (problem.detail) {
        await expect(page.getByText(problem.detail, { exact: false })).toHaveCount(0);
      }
      await expectNoEnglishInterfaceText(page, "designer after a refused save");
    });
  });
});
