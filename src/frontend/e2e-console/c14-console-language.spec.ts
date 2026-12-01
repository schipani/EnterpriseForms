import { expect, test, type Browser, type BrowserContext, type Page } from "@playwright/test";
import { en } from "../apps/platform-console/src/i18n/en";
import { fr } from "../apps/platform-console/src/i18n/fr";
import { fill } from "../e2e/c14-catalogs";
import { expectAxeClean, expectFrenchPage, expectInterfaceLanguage, expectNoClippedText, expectNoEnglishInterfaceText, expectNoHorizontalScroll } from "../e2e/c14-support";
import { N, OPERATORS, RUN, createOrganization, type OperatorKey } from "./support";

/**
 * Phase C14 Platform Console in English and French (AC-C14-02, -15, -21; §3.1, I-C14-8). The Console has no preference record: its
 * language is the explicit choice of the header switcher (`data-testid="console-language"`), kept per browser in `localStorage`
 * (`ef-console-language`, exactly `en` or `fr`; anything else ignored), shared with the other Console tabs of the browser through the
 * Console-only BroadcastChannel `ef-console-language`; otherwise the browser's language (`fr`/`fr-*` → French, else English). Every
 * Console page renders French with axe clean and no horizontal scroll at 320/768/1440 px and the 200%/400% zoom equivalents, and a
 * server refusal renders from its code in French. Texts come from the Console catalogs. Isolated security-test console only.
 */

type ConsoleKey = keyof typeof en;
const t = (language: "en" | "fr", key: ConsoleKey, params: Record<string, string | number> = {}) => fill((language === "fr" ? fr : en)[key], params, language);

const STORAGE_KEY = "ef-console-language";

/** A browser for the Console: `locale` is the browser language; `stored` pre-sets the Console choice in localStorage. */
async function consoleBrowser(browser: Browser, options: { locale?: string; stored?: string; width?: number; height?: number } = {}): Promise<{ context: BrowserContext; page: Page }> {
  const context = await browser.newContext({ locale: options.locale ?? "en-CA", viewport: { width: options.width ?? 1440, height: options.height ?? 900 } });
  if (options.stored !== undefined) {
    await context.addInitScript(
      ([key, value]) => {
        try {
          if (window.localStorage.getItem("c14-e2e-seeded") === null) {
            window.localStorage.setItem(key!, value!);
            window.localStorage.setItem("c14-e2e-seeded", "1");
          }
        } catch {
          // storage unavailable: the browser language applies
        }
      },
      [STORAGE_KEY, options.stored],
    );
  }
  return { context, page: await context.newPage() };
}

async function signIn(page: Page, operator: OperatorKey, language: "en" | "fr"): Promise<void> {
  await page.goto("/platform/sign-in");
  await page.getByRole("button", { name: t(language, "console.signIn.signInAs", { name: OPERATORS[operator].name }) }).click();
  await expect(page.getByRole("heading", { level: 1, name: t(language, "console.approvals.heading") })).toBeVisible();
}

const switcher = (page: Page) => page.getByTestId("console-language");
const languageButton = (page: Page, nativeName: "English" | "Français") => switcher(page).getByRole("button", { name: nativeName, exact: true });

async function stored(page: Page): Promise<string | null> {
  return page.evaluate((key) => window.localStorage.getItem(key), STORAGE_KEY);
}

test.describe("C14 Platform Console language", () => {
  test("the switcher changes the language at once, keeps it per browser across reloads and reaches the other Console tab (AC-C14-02, -21)", async ({ browser }) => {
    const { context, page } = await consoleBrowser(browser, { locale: "en-CA" });
    try {
      await signIn(page, "dana", "en");
      await expectInterfaceLanguage(page, "en");
      await expect(switcher(page)).toHaveAttribute("role", "group");
      await expect(page.getByRole("group", { name: t("en", "console.language.label") })).toBeVisible();
      await expect(languageButton(page, "English")).toHaveAttribute("aria-pressed", "true");
      await expect(languageButton(page, "Français")).toHaveAttribute("lang", "fr");

      const other = await context.newPage();
      await other.goto("/platform/organizations");
      await expect(other.getByRole("heading", { level: 1, name: t("en", "console.organizations.heading") })).toBeVisible();

      // Keyboard: Tab to "Français", Space chooses it.
      const french = languageButton(page, "Français");
      for (let i = 0; i < 40 && !(await french.evaluate((element) => element === document.activeElement)); i++) {
        await page.keyboard.press("Tab");
      }
      await expect(french).toBeFocused();
      await page.keyboard.press("Space");
      await expectInterfaceLanguage(page, "fr");
      await expect(page.getByRole("heading", { level: 1, name: t("fr", "console.approvals.heading") })).toBeVisible();
      await expect(page.getByRole("group", { name: t("fr", "console.language.label") })).toBeVisible();
      await expect(languageButton(page, "Français")).toHaveAttribute("aria-pressed", "true");
      expect(await stored(page)).toBe("fr");

      // The other open Console tab follows without reload (Console-only channel).
      await expect(other.locator("html")).toHaveAttribute("lang", "fr", { timeout: 10_000 });
      await expect(other.getByRole("heading", { level: 1, name: t("fr", "console.organizations.heading") })).toBeVisible();

      await page.reload();
      await expect(page.getByRole("heading", { level: 1, name: t("fr", "console.approvals.heading") })).toBeVisible();
      await expectInterfaceLanguage(page, "fr");

      await languageButton(other, "English").click();
      await expectInterfaceLanguage(other, "en");
      await expect(page.locator("html")).toHaveAttribute("lang", "en", { timeout: 10_000 });
      expect(await stored(page)).toBe("en");
    } finally {
      await context.close();
    }
  });

  test("without a choice the Console follows the browser; an invalid stored value is ignored (I-C14-8, AC-C14-24)", async ({ browser }) => {
    for (const [locale, storedValue, expected] of [
      ["fr-CA", undefined, "fr"],
      ["fr-FR", undefined, "fr"],
      ["ja-JP", undefined, "en"],
      ["fr-CA", "de", "fr"],
      ["fr-CA", "FR", "fr"],
      ["en-CA", "fr-CA", "en"],
      ["en-CA", "fr", "fr"],
      ["fr-CA", "en", "en"],
    ] as const) {
      const { context, page } = await consoleBrowser(browser, { locale, ...(storedValue !== undefined ? { stored: storedValue } : {}) });
      try {
        await page.goto("/platform/sign-in");
        await expect(page.getByRole("heading", { level: 1, name: t(expected, "console.signIn.heading") })).toBeVisible();
        await expectInterfaceLanguage(page, expected);
      } finally {
        await context.close();
      }
    }
  });

  test("every Console page renders French with axe clean at 1440 px; sign-in, approvals and review at every size and zoom (AC-C14-15, -21)", async ({ browser }) => {
    test.setTimeout(420_000);
    const org = await createOrganization(`c14-fr-${RUN}`);
    const person = N("Française Fabienne");
    const { requestId } = await org.request(person);
    const sizes = [
      { width: 1440, height: 900 },
      { width: 768, height: 1024 },
      { width: 320, height: 720 },
      { width: 720, height: 900 },
      { width: 360, height: 900 },
    ];
    const { context, page } = await consoleBrowser(browser, { locale: "en-CA", stored: "fr" });
    try {
      for (const size of sizes) {
        await page.setViewportSize(size);
        await page.goto("/platform/sign-in");
        await expect(page.getByRole("heading", { level: 1, name: t("fr", "console.signIn.heading") })).toBeVisible();
        await checkFrench(page, `sign-in @ ${size.width}`);
      }
      await page.setViewportSize({ width: 1440, height: 900 });
      await signIn(page, "dana", "fr");
      for (const size of sizes) {
        await page.setViewportSize(size);
        await page.goto("/platform/approvals");
        await expect(page.getByRole("heading", { level: 1, name: t("fr", "console.approvals.heading") })).toBeVisible();
        await checkFrench(page, `approvals @ ${size.width}`);
        await page.goto(`/platform/approvals/${org.organizationId}/${requestId}`);
        await expect(page.getByRole("heading", { level: 1, name: t("fr", "console.review.heading") })).toBeVisible();
        await expect(page.getByTestId("fingerprint")).toBeVisible();
        await checkFrench(page, `review @ ${size.width}`);
      }
      await page.setViewportSize({ width: 1440, height: 900 });
      for (const [path, heading] of [
        ["/platform/organizations", "console.organizations.heading"],
        [`/platform/organizations/${org.organizationId}`, "console.shell.pageTitle.organization"],
        ["/platform/onboarding", "console.onboarding.heading"],
        ["/platform/onboarding/new", "console.shell.pageTitle.onboardingNew"],
        ["/platform/recovery", "console.recovery.heading"],
        [`/platform/recovery/new?organizationId=${org.organizationId}`, "console.recoveryNew.heading"],
        ["/platform/no-such-page", "console.shell.notFound.heading"],
      ] as const) {
        await page.goto(path);
        await expect(page.getByRole("heading", { level: 1 }).first()).toBeVisible();
        if (heading !== "console.shell.pageTitle.organization") {
          await expect(page.getByRole("heading", { level: 1, name: t("fr", heading) })).toBeVisible();
        }
        await checkFrench(page, path);
        await page.setViewportSize({ width: 320, height: 720 });
        await expectNoHorizontalScroll(page, `${path} @ 320`);
        await expectNoClippedText(page, `${path} @ 320`);
        await page.setViewportSize({ width: 1440, height: 900 });
      }
      await org.cancel(requestId).catch(() => undefined);
    } finally {
      await context.close();
    }
  });

  test("a refusal from the Authority renders from its code in French, never by its English detail (AC-C14-21)", async ({ browser }) => {
    test.setTimeout(240_000);
    const { context, page } = await consoleBrowser(browser, { locale: "fr-CA" });
    try {
      await signIn(page, "ellis", "fr");
      const organization = N("Organisation en double");
      const createRequest = async (label: string) => {
        await page.goto("/platform/onboarding/new");
        await expect(page.getByRole("heading", { level: 1, name: t("fr", "console.shell.pageTitle.onboardingNew") })).toBeVisible();
        await page.getByRole("textbox", { name: new RegExp(escape(t("fr", "console.common.organizationName"))) }).fill(organization);
        for (const n of [1, 2, 3]) {
          await page.getByRole("textbox", { name: new RegExp(escape(t("fr", "console.onboardingNew.ownerSubject", { n }))) }).fill(`c14-${RUN}-${label}-owner-${n}`);
          await page.getByRole("textbox", { name: new RegExp(escape(t("fr", "console.onboardingNew.ownerDisplayName", { n }))) }).fill(`Propriétaire ${n} ${RUN}`);
          await page.getByRole("combobox", { name: new RegExp(escape(t("fr", "console.onboardingNew.ownerMethod", { n }))) }).click();
          await page.getByRole("option", { name: t("fr", "console.verificationMethod.SupportCallback") }).click();
          await page.getByRole("textbox", { name: new RegExp(escape(t("fr", "console.onboardingNew.ownerReference", { n }))) }).fill(`TICKET-${RUN}-${label}-${n}`);
        }
        await page.getByRole("textbox", { name: new RegExp(escape(t("fr", "console.common.yourJustification"))) }).fill("Nouveau contrat client signé ; propriétaires vérifiés par rappel.");
        // Submit and return the create response. (Returning the waitForResponse promise from this async function and clicking after
        // the `await` deadlocked: awaiting an async function also awaits a promise it returns, so the click never happened.)
        const response = page.waitForResponse((r) => r.request().method() === "POST" && /\/console-api\/.*\/organization-onboarding$/.test(new URL(r.url()).pathname));
        await page.getByRole("button", { name: t("fr", "console.onboardingNew.createRequest") }).click();
        return response;
      };

      const first = await createRequest("a");
      expect(first.ok(), "first onboarding request").toBe(true);
      await expect(page.getByRole("heading", { level: 1, name: t("fr", "console.shell.pageTitle.onboardingDetail") })).toBeVisible();
      await expectNoEnglishInterfaceText(page, "onboarding request details");
      await expectAxeClean(page, "onboarding request details in French");

      // The same organization name again: the Authority refuses; the page shows the catalogued French message for the code.
      const refused = await createRequest("b");
      expect(refused.status(), "the duplicate name is refused").toBeGreaterThanOrEqual(400);
      const problem = (await refused.json().catch(() => ({}))) as { detail?: string };
      await expect(page.getByText(t("fr", "console.error.organizationNameConflict.title")).first()).toBeVisible();
      await expect(page.getByText(t("fr", "console.error.organizationNameConflict.message")).first()).toBeVisible();
      await expect(page.getByText(t("en", "console.error.organizationNameConflict.title"), { exact: true })).toHaveCount(0);
      if (problem.detail) {
        await expect(page.getByText(problem.detail, { exact: false })).toHaveCount(0);
      }
      await expectFrenchPage(page, "onboarding refusal");
    } finally {
      await context.close();
    }
  });
});

function escape(value: string): string {
  return value.replace(/[.*+?^${}()|[\]\\]/g, "\\$&");
}

async function checkFrench(page: Page, label: string): Promise<void> {
  await expectFrenchPage(page, label);
  await expectAxeClean(page, label);
  await expectNoHorizontalScroll(page, label);
  await expectNoClippedText(page, label);
}
