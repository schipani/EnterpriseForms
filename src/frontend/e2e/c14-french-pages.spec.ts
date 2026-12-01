import { expect, test, type Browser, type Page } from "@playwright/test";
import type { Persona } from "./support";
import { frenchFor, frenchForTemplate, hasMessage, messagePattern, text } from "./c14-catalogs";
import {
  VIEWPORTS,
  createMultilingualForm,
  createRecord,
  expectAxeClean,
  expectFrenchPage,
  expectFrenchPageAt,
  expectNoClippedText,
  expectNoEnglishInterfaceText,
  expectNoHorizontalScroll,
  openPage,
  personaSession,
  run,
  setLanguagePreference,
  userIdOf,
  type Json,
  type PersonaSession,
} from "./c14-support";

/**
 * Phase C14 French web application (AC-C14-01, -03, -04, -06, -15): with an Explicit French preference every in-scope page renders
 * French — `<html lang="fr">`, no English catalog text left, accessible names in French — and passes axe (WCAG 2.2 AA) without
 * horizontal scrolling or clipped text. The representative pages (dashboard, My Records, the record workspace and its tabs, the
 * designer, the Language preference page) are checked at 320/768/1440 px and at the 200%/400% zoom equivalents; every other page is
 * checked at 1440 px (all checks) and 320 px (French, overflow and clipping). Keyboard operation and focus of a dialog, and a server
 * refusal rendered from its code and reason, are checked in French. The existing English specs are the English regression.
 *
 * Setup: the designer publishes one synthetic form with French translations and a French form name; the clerk creates a record.
 * Every persona's language preference is restored to OrganizationDefault in `finally`.
 */

const formName = `C14 Pages ${run}`;
const ids = { form: "", record: "" };

test.describe.configure({ mode: "serial" });

async function inFrench(browser: Browser, persona: Persona, body: (session: PersonaSession) => Promise<void>): Promise<void> {
  const session = await personaSession(browser, persona, { locale: "en-CA" });
  try {
    await setLanguagePreference(session.api, "Explicit", "fr");
    await body(session);
  } finally {
    await setLanguagePreference(session.api, "OrganizationDefault").catch(() => undefined);
    await session.context.close();
  }
}

/** All five sizes, every check (representative pages). */
async function fullMatrix(page: Page, path: string, label: string, prepare?: (page: Page) => Promise<void>): Promise<void> {
  for (const viewport of VIEWPORTS) {
    await page.setViewportSize({ width: viewport.width, height: viewport.height });
    await openPage(page, path);
    if (prepare) {
      await prepare(page);
    }
    await expectFrenchPageAt(page, `${label} @ ${viewport.name}`);
  }
  await page.setViewportSize({ width: 1440, height: 900 });
}

/** Smoke: 1440 px with every check, 320 px with French, overflow and clipping. */
async function smoke(page: Page, path: string, label: string): Promise<void> {
  await page.setViewportSize({ width: 1440, height: 900 });
  await openPage(page, path);
  await expectFrenchPageAt(page, `${label} @ 1440`);
  await page.setViewportSize({ width: 320, height: 720 });
  await openPage(page, path);
  await expectFrenchPage(page, `${label} @ 320`);
  await expectNoHorizontalScroll(page, `${label} @ 320`);
  await expectNoClippedText(page, `${label} @ 320`);
  await page.setViewportSize({ width: 1440, height: 900 });
}

test.describe("C14 French web application pages", () => {
  test("setup: a published form with French translations and a French name; a clerk's record", async ({ browser }) => {
    test.setTimeout(240_000);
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
  });

  test("dashboard, My Records and the record workspace in French at every size, with axe (AC-C14-01, -15)", async ({ browser }) => {
    test.setTimeout(600_000);
    await inFrench(browser, "clerk", async ({ page }) => {
      await fullMatrix(page, "/app/dashboard", "dashboard");
      await fullMatrix(page, "/app/records", "My Records");
      await fullMatrix(page, `/app/records/${ids.record}`, "record details", async (p) => {
        await expect(p.locator("[data-form-language]").first()).toBeVisible({ timeout: 60_000 });
      });
      await fullMatrix(page, `/app/records/${ids.record}?tab=sharing`, "record sharing and access");
    });
  });

  test("the designer and the Language preference page in French at every size, with axe (AC-C14-01, -15)", async ({ browser }) => {
    test.setTimeout(600_000);
    await inFrench(browser, "designer", async ({ page }) => {
      await fullMatrix(page, `/app/forms/${ids.form}/design`, "designer");
      await fullMatrix(page, "/app/user/language", "Language preference");
    });
  });

  test("record history and activity render their change kinds and audit actions in French from codes (AC-C14-06)", async ({ browser }) => {
    test.setTimeout(240_000);
    await inFrench(browser, "clerk", async ({ page }) => {
      await smoke(page, `/app/records/${ids.record}?tab=history`, "record history");
      await expect(page.getByText(text("fr", "history.changeKind.Created")).first()).toBeVisible();
      await smoke(page, `/app/records/${ids.record}?tab=activity`, "record activity");
      await smoke(page, "/app/activity", "My activity");
    });
  });

  test("every other clerk page renders French (smoke at 1440 and 320 px)", async ({ browser }) => {
    test.setTimeout(900_000);
    await inFrench(browser, "clerk", async ({ page }) => {
      for (const [path, label] of [
        ["/app/forms", "forms catalog"],
        [`/app/records/${ids.record}/sharing`, "record sharing page"],
        [`/app/records?form=${ids.form}`, "records search"],
        ["/app/exports/new", "export builder"],
        ["/app/imports/new", "import center"],
        ["/app/jobs", "My jobs"],
        ["/app/uploads", "upload center"],
        ["/app/notifications", "notifications"],
        ["/app/me/access", "my access"],
        ["/app/user", "My profile"],
        ["/app/user/regional", "regional preferences"],
        ["/app/user/text-size", "text size"],
      ] as const) {
        await smoke(page, path, label);
      }
    });
  });

  test("organization and people administration render French for the owner (smoke at 1440 and 320 px)", async ({ browser }) => {
    test.setTimeout(900_000);
    await inFrench(browser, "owner", async ({ page }) => {
      for (const [path, label] of [
        ["/app/organization", "organization overview"],
        ["/app/organization/users", "people"],
        ["/app/organization/teams", "teams"],
        ["/app/organization/regional", "organization regional settings"],
        ["/app/organization/language", "organization language"],
        ["/app/organization/branding", "branding"],
        ["/app/organization/data-protection", "data protection"],
        ["/app/organization/search-approvals", "search approvals"],
      ] as const) {
        await smoke(page, path, label);
      }
    });
  });

  test("security pages render French for the Security Administrator, the audit explorer's refusal included (smoke)", async ({ browser }) => {
    test.setTimeout(600_000);
    await inFrench(browser, "security", async ({ page }) => {
      for (const [path, label] of [
        ["/app/security", "security home"],
        ["/app/security/incidents", "security incidents"],
        ["/app/security/audit", "audit explorer (no Security Auditor role)"],
        ["/app/security/audit/commands", "security command timeline"],
      ] as const) {
        await smoke(page, path, label);
      }
    });
    await inFrench(browser, "designer", async ({ page }) => {
      await smoke(page, "/app/forms/new", "new form");
    });
  });

  test("accessible names of the shell are French: skip link, primary navigation, account menu and its items (AC-C14-01)", async ({ browser }) => {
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
