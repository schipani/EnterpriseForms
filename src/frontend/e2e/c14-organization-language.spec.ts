import { expect, test, type Browser, type Page } from "@playwright/test";
import { messagePattern, text } from "./c14-catalogs";
import { assertVerifiedOrigin } from "./isolation";
import { apiAs, expectInterfaceLanguage, personaSession, setLanguagePreference, setOrganizationLanguage, signInAs, type Api, type Json } from "./c14-support";

/**
 * Phase C14 AC-C14-25 in the browser (WP-0 §3.1, §3.6; CLAUDE.md §4F "on cross-tenant user access, resolve settings for the ACTIVE
 * tenant"): the interface language re-resolves for the active organization and person, with no stale formatting or cached
 * preferences; cross-tab preference messages are organization-scoped; an Explicit choice is never overwritten.
 *
 * What the isolated Testing stack allows. Its development login has ONE seeded organization: every persona is a different person of
 * that organization, and no persona is the same person (issuer + subject) in a second organization. The browser checks that do not
 * need a second organization therefore always run:
 *  1. organization-scoped cross-tab messages — a message on another organization's channel, or naming another organization on this
 *     organization's channel, or of the wrong shape, changes nothing; the same message for this organization does (so the negative
 *     check is not vacuous);
 *  2. a person switch inside one document (in-app sign-out, then another person signs in without a reload) resolves the new
 *     person's language at once, keeps no preference in browser storage and shows the new person's own saved modes.
 * The full two-organization case (one person, two organizations with different default languages) needs a development-login persona
 * for the same person in a second organization, which the Testing stack does not seed. It runs when the environment names that
 * fixture — `E2E_C14_TWO_ORGANIZATION_PERSONAS="<personaKeyA>,<personaKeyB>"`: two persona keys of ONE person, each an Organization
 * Owner of its organization (as an onboarded initial owner is) — and is skipped, saying so, otherwise. The Stage B class
 * `C14LanguagePreferenceTests` covers the same person in two organizations at the API level, and `FormattingSync.test.tsx` the
 * client's reset on an organization change.
 */

/** Development login by any persona key (the buttons' accessible names end in "(<key>)"), staying in the current document. */
async function clickPersona(page: Page, personaKey: string): Promise<void> {
  assertVerifiedOrigin(page.url());
  await page.getByRole("button", { name: new RegExp("\\(" + personaKey.replace(/[.*+?^${}()|[\]\\]/g, "\\$&") + "\\)$") }).click();
  await page.waitForURL(/\/app\/dashboard/);
  await expect(page.getByRole("heading", { level: 1 }).first()).toBeVisible();
}

async function organizationIdOf(api: Api): Promise<string> {
  const id = (await api.get("/api/v1/session"))["organizationId"];
  expect(typeof id === "string" && id.length > 0, "the session names its organization").toBe(true);
  return id as string;
}

/** Restores a persona's language preference through a fresh session (its earlier session may be signed out). */
async function restorePreference(browser: Browser, persona: "clerk" | "reader"): Promise<void> {
  const session = await personaSession(browser, persona);
  try {
    await setLanguagePreference(session.api, "OrganizationDefault");
  } finally {
    await session.context.close();
  }
}

test.describe("C14 organization-scoped language (AC-C14-25)", () => {
  test("a preference message of another organization, or of the wrong shape, changes nothing; one of this organization does", async ({ browser }) => {
    test.setTimeout(180_000);
    const clerk = await personaSession(browser, "clerk", { locale: "en-CA" });
    try {
      const page = clerk.page;
      // Baseline French: <html lang="fr"> can only come from the tab's own completed preference read (the browser locale is
      // en-CA, so English would also be the fallback shown before that read), so the server change below cannot race it.
      await setLanguagePreference(clerk.api, "Explicit", "fr");
      await page.goto("/app/records");
      await expectInterfaceLanguage(page, "fr");
      const organizationId = await organizationIdOf(clerk.api);
      const otherOrganizationId = "0199a2b3-c4d5-7e6f-8123-0000000c1425";
      expect(otherOrganizationId).not.toBe(organizationId);

      // The preference changes on the server WITHOUT any tab announcing it (a direct API call, not the application): this tab
      // keeps French until something makes it read its preferences again.
      await setLanguagePreference(clerk.api, "OrganizationDefault");
      const preferenceReads: string[] = [];
      page.on("request", (request) => {
        if (request.method() === "GET" && new URL(request.url()).pathname === "/api/v1/me/preferences") {
          preferenceReads.push(request.url());
        }
      });

      const post = (channelOrganization: string, message: Json) =>
        page.evaluate(
          async ({ channelName, body }) => {
            const channel = new BroadcastChannel(channelName);
            channel.postMessage(body);
            await new Promise((resolve) => setTimeout(resolve, 300));
            channel.close();
          },
          { channelName: `ef-preferences:${channelOrganization}`, body: message },
        );

      // Another organization's channel; another organization named on this organization's channel; extra fields; a bad revision.
      await post(otherOrganizationId, { kind: "preferences-changed", organizationId: otherOrganizationId, revision: "999999.999999" });
      await post(organizationId, { kind: "preferences-changed", organizationId: otherOrganizationId, revision: "999999.999999" });
      await post(organizationId, { kind: "preferences-changed", organizationId, revision: "999999.999999", languageCode: "fr" });
      await post(organizationId, { kind: "preferences-changed", organizationId, revision: "<script>" });
      await page.waitForTimeout(3_000);
      await expect(page.locator("html")).toHaveAttribute("lang", "fr");
      // (Requests the API transport worker makes may not be reported to the page; the language is the binding check.)
      expect(preferenceReads, "no preference read was triggered by a foreign or malformed message").toEqual([]);

      // The well-formed message of THIS organization: the tab reads its preferences again and turns English (the organization's
      // default) without a reload.
      await post(organizationId, { kind: "preferences-changed", organizationId, revision: "999999.999999" });
      await expect(page.locator("html")).toHaveAttribute("lang", "en", { timeout: 10_000 });
      await expect(page.getByRole("link", { name: text("en", "shell.nav.dashboard"), exact: true }).first()).toBeVisible();
    } finally {
      await setLanguagePreference(clerk.api, "OrganizationDefault").catch(() => undefined);
      await clerk.context.close();
    }
  });

  test("another person signing in within the same document gets their own language at once, with no preference left in the browser", async ({ browser }) => {
    test.setTimeout(180_000);
    // The second person keeps the organization default (English); the first chooses French explicitly.
    await restorePreference(browser, "reader");
    const context = await browser.newContext({ locale: "en-CA", viewport: { width: 1440, height: 900 } });
    const page = await context.newPage();
    try {
      await signInAs(page, "clerk");
      await setLanguagePreference(await apiAs(page), "Explicit", "fr");
      await page.goto("/app/dashboard");
      await expectInterfaceLanguage(page, "fr");
      await page.evaluate(() => {
        (window as unknown as { __c14Document: string }).__c14Document = "same";
      });

      // In-app sign-out (the account menu), then the other person signs in on the login page of the SAME document.
      await page.getByRole("button", { name: messagePattern("fr", "shell.menu.account") }).click();
      await page.getByRole("menuitem", { name: text("fr", "shell.menu.signOut") }).click();
      await page.waitForURL(/\/login/);
      await clickPersona(page, "reader");
      expect(await page.evaluate(() => (window as unknown as { __c14Document?: string }).__c14Document), "no reload happened").toBe("same");

      // The reader's own language (OrganizationDefault → English) at once; nothing French is left from the previous person.
      await expectInterfaceLanguage(page, "en");
      await expect(page.getByRole("link", { name: text("en", "shell.nav.dashboard"), exact: true }).first()).toBeVisible();
      await page.getByRole("link", { name: text("en", "shell.nav.dashboard"), exact: true }).first().click();
      await expectInterfaceLanguage(page, "en");

      // No preference value is kept in browser storage (preferences live on the server, per organization and person).
      const stored = await page.evaluate(() => {
        const read = (storage: Storage) => Array.from({ length: storage.length }, (_, index) => `${storage.key(index)}=${storage.getItem(storage.key(index) ?? "") ?? ""}`);
        return [...read(window.localStorage), ...read(window.sessionStorage)];
      });
      expect(stored.filter((entry) => /prefer|language|locale|formLang|"fr"|=fr\b/i.test(entry)), "browser storage holds no language preference").toEqual([]);

      // The Language page shows the reader's own saved mode, not the previous person's Explicit French.
      await page.goto("/app/user/language");
      await expect(page.locator('main input[type="radio"][value="OrganizationDefault"]')).toBeChecked();
    } finally {
      await context.close();
      await restorePreference(browser, "clerk");
    }
  });

  test("one person in two organizations: each organization's language after signing in to it; another organization's tab is unaffected; Explicit kept", async ({ browser }) => {
    const fixture = (process.env["E2E_C14_TWO_ORGANIZATION_PERSONAS"] ?? "").split(",").map((key) => key.trim()).filter(Boolean);
    test.skip(
      fixture.length !== 2,
      "needs E2E_C14_TWO_ORGANIZATION_PERSONAS=<personaKeyA>,<personaKeyB> — one person's development-login personas in two organizations, each an Organization Owner; the Testing stack seeds no such person (see the spec header)",
    );
    test.setTimeout(300_000);
    const [personaA, personaB] = fixture as [string, string];
    const context = await browser.newContext({ locale: "en-CA", viewport: { width: 1440, height: 900 } });
    const tabB = await context.newPage();
    const tabA = await context.newPage();
    const restore: Array<() => Promise<void>> = [];
    try {
      // Organization B: default English; the person in OrganizationDefault there.
      await tabB.goto("/login");
      await clickPersona(tabB, personaB);
      const apiB = await apiAs(tabB);
      const organizationB = await organizationIdOf(apiB);
      await setOrganizationLanguage(apiB, "en");
      await setLanguagePreference(apiB, "OrganizationDefault");
      await tabB.goto("/app/dashboard");
      await expectInterfaceLanguage(tabB, "en");

      // Organization A (same person, same browser, another tab): default French; OrganizationDefault resolves French there.
      await tabA.goto("/login");
      await clickPersona(tabA, personaA);
      const apiA = await apiAs(tabA);
      const organizationA = await organizationIdOf(apiA);
      expect(organizationA, "the two personas are in different organizations").not.toBe(organizationB);
      await setOrganizationLanguage(apiA, "fr");
      // Restored at the end through the then-current session of organization A (the browser's cookie changes with each sign-in).
      restore.push(async () => setOrganizationLanguage(await apiAs(tabA), "en"));
      await setLanguagePreference(apiA, "OrganizationDefault");
      await tabA.goto("/app/dashboard");
      await expectInterfaceLanguage(tabA, "fr");

      // A preference change in organization A is announced on A's channel only: the organization-B tab (still showing B, its
      // channel B) neither changes language nor re-reads its preferences.
      const readsInB: string[] = [];
      tabB.on("request", (request) => {
        if (new URL(request.url()).pathname === "/api/v1/me/preferences") {
          readsInB.push(request.url());
        }
      });
      await setLanguagePreference(apiA, "Explicit", "ru");
      await tabA.evaluate(
        async ({ organizationId }) => {
          const channel = new BroadcastChannel(`ef-preferences:${organizationId}`);
          channel.postMessage({ kind: "preferences-changed", organizationId, revision: "999999.999999" });
          await new Promise((resolve) => setTimeout(resolve, 300));
          channel.close();
        },
        { organizationId: organizationA },
      );
      await tabB.waitForTimeout(3_000);
      await expect(tabB.locator("html")).toHaveAttribute("lang", "en");
      expect(readsInB, "the organization-B tab ignored organization A's message").toEqual([]);

      // Signing in to B again (same browser): English, nothing stale from A; then back to A: A's Explicit choice is unchanged.
      await tabB.goto("/login");
      await clickPersona(tabB, personaB);
      await tabB.goto("/app/dashboard");
      await expectInterfaceLanguage(tabB, "en");
      await tabA.goto("/login");
      await clickPersona(tabA, personaA);
      const again = await apiAs(tabA);
      const preferenceA = await again.get("/api/v1/me/preferences");
      expect([preferenceA["languagePreferenceMode"], preferenceA["languageCode"]], "organization A's Explicit choice is never overwritten").toEqual(["Explicit", "ru"]);
      restore.push(async () => setLanguagePreference(await apiAs(tabA), "OrganizationDefault"));
    } finally {
      for (const step of restore.reverse()) {
        await step().catch(() => undefined);
      }
      await context.close();
    }
  });
});
