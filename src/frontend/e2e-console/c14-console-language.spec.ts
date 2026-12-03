import { expect, test, type Browser, type BrowserContext, type Page } from "@playwright/test";
import { en } from "../apps/platform-console/src/i18n/en";
import { fr } from "../apps/platform-console/src/i18n/fr";
import { fill } from "../e2e/c14-catalogs";
import { VIEWPORTS, expectAxeClean, expectFrenchPage, expectInterfaceLanguage, expectNoClippedText, expectNoEnglishInterfaceText, expectNoFrenchInterfaceText, expectPageAt } from "../e2e/c14-support";
import { chooseOnboardingCountry } from "./c14b-support";
import { N, OPERATORS, RUN, createOrganization, type OperatorKey } from "./support";

/**
 * Phase C14 Platform Console in English and French (AC-C14-02, -15, -21; §3.1, I-C14-8). The Console has no preference record: its
 * language is the explicit choice of the header switcher (`data-testid="console-language"`), kept per browser in `localStorage`
 * (`ef-console-language`, exactly `en` or `fr`; anything else ignored), shared with the other Console tabs of the browser through the
 * Console-only BroadcastChannel `ef-console-language`; otherwise the browser's language (`fr`/`fr-*` → French, else English). Every
 * Console page renders in French AND in English (AC-C14-15, C14 final closure: the English counterpart of the French matrix) with
 * axe clean, no horizontal scroll, no clipped text and no catalog text of the other language at 320/768/1440 px and the 200%/400%
 * zoom equivalents, and a server refusal renders from its code in French. Texts come from the Console catalogs. Isolated
 * security-test console only.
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

// ---------------------------------------------------------------------------------------------------------------------------------
// Data for the Console page matrix: one fresh single-owner organization with a pending membership request (review page), one
// onboarding request (onboarding detail) and one recovery case for the organization (recovery detail). Created once per worker by
// the operator "frankie" through the English Console (the same steps as organization-onboarding.spec.ts and owner-recovery.spec.ts),
// so the French checks start from existing records.

type ConsoleData = { organizationId: string; requestId: string; onboardingRequestId: string; recoveryCaseId: string };
let consoleData: Promise<ConsoleData> | null = null;

function ensureConsoleData(browser: Browser): Promise<ConsoleData> {
  consoleData ??= (async () => {
    const org = await createOrganization(`c14-matrix-${RUN}`);
    const { requestId } = await org.request(N("Française Fabienne"));
    const { context, page } = await consoleBrowser(browser, { locale: "en-CA", stored: "en" });
    try {
      await signIn(page, "frankie", "en");
      // Onboarding request (PG-073 → PG-074).
      await page.goto("/platform/onboarding/new");
      await expect(page.getByRole("heading", { level: 1, name: t("en", "console.shell.pageTitle.onboardingNew") })).toBeVisible();
      await page.getByRole("textbox", { name: new RegExp(escape(t("en", "console.common.organizationName"))) }).fill(N("C14 Matrix Onboarding"));
      await chooseOnboardingCountry(page, "Canada", "en");
      for (const n of [1, 2, 3]) {
        await page.getByRole("textbox", { name: new RegExp(escape(t("en", "console.onboardingNew.ownerSubject", { n }))) }).fill(`c14-matrix-${RUN}-owner-${n}`);
        await page.getByRole("textbox", { name: new RegExp(escape(t("en", "console.onboardingNew.ownerDisplayName", { n }))) }).fill(`Owner ${n} ${RUN}`);
        await page.getByRole("combobox", { name: new RegExp(escape(t("en", "console.onboardingNew.ownerMethod", { n }))) }).click();
        await page.getByRole("option", { name: t("en", "console.verificationMethod.SupportCallback") }).click();
        await page.getByRole("textbox", { name: new RegExp(escape(t("en", "console.onboardingNew.ownerReference", { n }))) }).fill(`TICKET-${RUN}-matrix-${n}`);
      }
      await page.getByRole("textbox", { name: new RegExp(escape(t("en", "console.common.yourJustification"))) }).fill("New customer contract signed and owners verified by call-back.");
      await page.getByRole("button", { name: t("en", "console.onboardingNew.createRequest") }).click();
      await page.waitForURL(/\/platform\/onboarding\/[0-9a-f-]{36}$/i);
      const onboardingRequestId = /\/platform\/onboarding\/([0-9a-f-]{36})$/i.exec(new URL(page.url()).pathname)![1]!;

      // Recovery case for the single-owner organization (PG-075).
      await page.goto(`/platform/recovery/new?organizationId=${org.organizationId}`);
      await expect(page.getByRole("heading", { level: 1, name: t("en", "console.recoveryNew.heading") })).toBeVisible();
      await page.getByRole("textbox", { name: new RegExp(escape(t("en", "console.recoveryNew.incidentReference"))) }).fill(`INC-${RUN}-c14`);
      await page.getByRole("textbox", { name: new RegExp(escape(t("en", "console.common.yourJustification"))) }).fill("The only owner left the company; the customer asked for recovery.");
      await page.getByRole("button", { name: t("en", "console.recoveryNew.proposeIdentity") }).click();
      await page.getByRole("textbox", { name: new RegExp("^" + escape(t("en", "console.common.subjectIdentifier"))) }).fill(`rec-${RUN}-c14-new-owner`);
      await page.getByRole("textbox", { name: new RegExp("^" + escape(t("en", "console.common.displayName"))) }).fill(`Replacement ${RUN}`);
      await page.getByRole("button", { name: t("en", "console.recoveryNew.addIdentity") }).click();
      await expect(page.getByRole("list", { name: t("en", "console.recoveryNew.selectedList") }).getByRole("listitem")).toHaveCount(1);
      await page.getByRole("combobox", { name: new RegExp(escape(t("en", "console.recoveryNew.replacementMethod", { n: 1 }))) }).click();
      await page.getByRole("option", { name: t("en", "console.verificationMethod.SupportCallback") }).click();
      await page.getByRole("textbox", { name: new RegExp(escape(t("en", "console.recoveryNew.replacementReference", { n: 1 }))) }).fill(`TICKET-${RUN}-c14-rec`);
      await page.getByRole("button", { name: t("en", "console.recoveryNew.validate") }).click();
      await expect(page.getByText(t("en", "console.common.checkPassed"))).toBeVisible();
      await page.getByRole("button", { name: t("en", "console.recoveryNew.createCase") }).click();
      await page.waitForURL(/\/platform\/recovery\/[0-9a-f-]{36}$/i);
      const recoveryCaseId = /\/platform\/recovery\/([0-9a-f-]{36})$/i.exec(new URL(page.url()).pathname)![1]!;
      return { organizationId: org.organizationId, requestId, onboardingRequestId, recoveryCaseId };
    } finally {
      await context.close();
    }
  })();
  return consoleData;
}

type ConsolePage = { label: string; path: (data: ConsoleData) => string; heading?: ConsoleKey; ready?: string; signedIn: boolean; dialogs?: boolean };

/** Every Platform Console page (router: sign-in, approvals, review, organizations, organization, onboarding ×3, recovery ×3, not found). */
const CONSOLE_PAGES: ConsolePage[] = [
  { label: "sign-in", path: () => "/platform/sign-in", heading: "console.signIn.heading", signedIn: false },
  { label: "operator approvals", path: () => "/platform/approvals", heading: "console.approvals.heading", signedIn: true },
  { label: "membership review", path: (d) => `/platform/approvals/${d.organizationId}/${d.requestId}`, heading: "console.review.heading", ready: "fingerprint", signedIn: true, dialogs: true },
  { label: "organizations", path: () => "/platform/organizations", heading: "console.organizations.heading", signedIn: true },
  { label: "organization details", path: (d) => `/platform/organizations/${d.organizationId}`, signedIn: true },
  { label: "onboarding queue", path: () => "/platform/onboarding", heading: "console.onboarding.heading", signedIn: true },
  { label: "new organization", path: () => "/platform/onboarding/new", heading: "console.shell.pageTitle.onboardingNew", signedIn: true },
  { label: "onboarding request", path: (d) => `/platform/onboarding/${d.onboardingRequestId}`, heading: "console.shell.pageTitle.onboardingDetail", signedIn: true, dialogs: true },
  { label: "owner recovery queue", path: () => "/platform/recovery", heading: "console.recovery.heading", signedIn: true },
  { label: "new recovery case", path: (d) => `/platform/recovery/new?organizationId=${d.organizationId}`, heading: "console.recoveryNew.heading", signedIn: true },
  { label: "recovery case", path: (d) => `/platform/recovery/${d.recoveryCaseId}`, heading: "console.shell.pageTitle.recoveryDetail", ready: "approval-progress", signedIn: true, dialogs: true },
  { label: "not found", path: () => "/platform/no-such-page", heading: "console.shell.notFound.heading", signedIn: true },
];

/** Every decision this operator may take on the page (approve, reject, cancel case) opens its dialog, which is checked and closed. */
async function checkDecisionDialogs(page: Page, label: string, language: "en" | "fr" = "fr"): Promise<void> {
  await page.getByRole("textbox", { name: new RegExp(escape(t(language, "console.common.yourJustification"))) }).fill(language === "fr" ? "Vérifié auprès du propriétaire par téléphone." : "Verified with the owner by telephone.");
  let opened = 0;
  for (const key of ["console.decision.approve", "console.decision.reject", "console.recoveryDetail.cancelCase"] as const) {
    const button = page.getByRole("button", { name: t(language, key), exact: true });
    if ((await button.count()) === 0 || !(await button.first().isEnabled())) {
      continue;
    }
    await button.first().click();
    const dialog = page.getByRole("dialog");
    await expect(dialog).toBeVisible();
    await expect(dialog.getByText(t(language, "console.decision.syntheticNotice"))).toBeVisible();
    if (language === "fr") {
      await expectNoEnglishInterfaceText(page, `${label}: ${key} dialog`, dialog);
    } else {
      await expectNoFrenchInterfaceText(page, `${label}: ${key} dialog`, dialog);
    }
    await expectAxeClean(page, `${label}: ${key} dialog`, '[role="dialog"]');
    await expectNoClippedText(page, `${label}: ${key} dialog`);
    await dialog.getByRole("button", { name: new RegExp(`^(?:${escape(t(language, "console.common.goBack"))}|${escape(t(language, "console.common.cancel"))})$`) }).click();
    await expect(dialog).toBeHidden();
    opened++;
  }
  expect(opened, `${label}: at least one decision dialog was opened`).toBeGreaterThan(0);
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

  /**
   * Every Console page in French and in English at every size (VIEWPORTS: 1440/768/320 px, 200% = 720 px, 400% = 320 x 256 px): the
   * page's language, no catalog text of the other language, axe, no horizontal scroll, no clipped text. The detail pages also open the
   * approve and reject decision dialogs (with the synthetic-evidence notice) at every size and check them the same way, then close
   * them without deciding. English uses the stored Console choice `en` in a French browser, so the choice (not the browser) decides.
   */
  for (const [language, name] of [["fr", "French"], ["en", "English"]] as const) {
    for (const item of CONSOLE_PAGES) {
      test(`${item.label} in ${name} at every size and zoom (AC-C14-15, -21)`, async ({ browser }) => {
        test.setTimeout(420_000);
        const data = await ensureConsoleData(browser);
        const { context, page } = await consoleBrowser(browser, { locale: language === "fr" ? "en-CA" : "fr-CA", stored: language });
        try {
          if (item.signedIn) {
            await signIn(page, "dana", language);
          }
          for (const viewport of VIEWPORTS) {
            await page.setViewportSize({ width: viewport.width, height: viewport.height });
            await page.goto(item.path(data));
            const heading = page.getByRole("heading", { level: 1 }).first();
            await expect(heading).toBeVisible();
            if (item.heading) {
              await expect(page.getByRole("heading", { level: 1, name: t(language, item.heading) })).toBeVisible();
            }
            if (item.ready) {
              await expect(page.getByTestId(item.ready)).toBeVisible();
            }
            const at = `${item.label} (${language}) @ ${viewport.name}`;
            await expectPageAt(page, language, at);
            if (item.dialogs) {
              await checkDecisionDialogs(page, at, language);
            }
          }
        } finally {
          await context.close();
        }
      });
    }
  }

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
        await chooseOnboardingCountry(page, "Canada", "fr");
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

