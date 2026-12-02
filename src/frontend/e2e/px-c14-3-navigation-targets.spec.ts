import AxeBuilder from "@axe-core/playwright";
import { expect, test, type Locator, type Page } from "@playwright/test";
import { messagePattern, text, type InterfaceLanguage } from "./c14-catalogs";
import { VIEWPORTS, expectInterfaceLanguage, openPage, personaSession, setLanguagePreference, type Viewport } from "./c14-support";

/**
 * PX-C14-3: the application shell's navigation targets never overlap (WCAG 2.2 SC 2.5.8 Target Size (Minimum)).
 *
 * Before the fix, the pinned compact bar put every primary link on one row from 1280 px. For the Security Administrator the three
 * security links made that row wider than its room, so at 1440 px the links ran under the Notifications link and axe reported
 * `target-size` (organization-administration.spec.ts, "a Security Administrator reads the overview…"). The compact bar now measures
 * whether the links fit and otherwise offers them in its Menu button.
 *
 * For the Security Administrator persona (the one organization-administration.spec.ts uses), in English and in French, at 1440/768/320 px
 * and the 200%/400% zoom equivalents (`VIEWPORTS`), on the Organization overview, for the full header at the top of the page and for
 * the pinned compact bar after scrolling:
 *  - no two visible interactive targets of the shell overlap, in particular the security links and the Notifications link
 *    (bounding boxes), and every target is at least 24 x 24 CSS px;
 *  - axe (WCAG 2.0/2.1/2.2 A and AA, and `target-size` on its own) reports nothing for the shell;
 *  - Tab visits the shell's targets in order with a visible focus indicator, each at least partly on screen;
 *  - when the compact bar's links are in the Menu button, the Menu offers every security destination (nothing is removed);
 *  - the account menu opened from the full header after scrolling keeps the header expanded while it is open, and closing it returns
 *    the focus to its trigger, which is still live (the header is never collapsed under an open header menu, WCAG 2.4.3).
 * Language independent: names come from the interface catalogues. Runs only on the isolated Testing stack (Playwright config, global
 * setup and `signInAs` refuse anything else); the persona's language preference is restored to the organization default afterwards.
 */

const SECURITY_LINK_KEYS = ["shell.nav.securityHome", "shell.nav.securityIncidents", "shell.nav.audit"] as const;
const AXE_TAGS = ["wcag2a", "wcag2aa", "wcag21a", "wcag21aa", "wcag22aa"];
const escapeRegExp = (value: string) => value.replace(/[.*+?^${}()|[\]\\]/g, "\\$&");

type Box = { x: number; y: number; width: number; height: number };
type Target = { name: string; box: Box };

/** The visible interactive targets inside `scope` (visually hidden 1 px elements and `visibility: hidden` ones excluded), in DOM order. */
async function visibleTargets(scope: Locator): Promise<Target[]> {
  return scope.evaluate((root) => {
    const candidates = Array.from(root.querySelectorAll<HTMLElement>("a[href], button, [role='button'], input, select, textarea, summary, [tabindex]:not([tabindex='-1'])"));
    return candidates
      .filter((element) => {
        const rect = element.getBoundingClientRect();
        return rect.width > 2 && rect.height > 2 && getComputedStyle(element).visibility === "visible" && element.closest("[inert]") === null;
      })
      .map((element) => {
        const rect = element.getBoundingClientRect();
        const name = (element.getAttribute("aria-label") ?? element.textContent ?? "").replace(/\s+/g, " ").trim();
        return { name, box: { x: rect.x, y: rect.y, width: rect.width, height: rect.height } };
      });
  });
}

/** Overlap area beyond 1 px in both directions (sub-pixel borders of neighbouring targets are not an overlap). */
function overlaps(a: Box, b: Box): boolean {
  const width = Math.min(a.x + a.width, b.x + b.width) - Math.max(a.x, b.x);
  const height = Math.min(a.y + a.height, b.y + b.height) - Math.max(a.y, b.y);
  return width > 1 && height > 1;
}

function expectNoOverlappingTargets(targets: Target[], label: string): void {
  const problems: string[] = [];
  for (let i = 0; i < targets.length; i++) {
    const target = targets[i]!;
    if (target.box.width < 24 || target.box.height < 24) {
      problems.push(`"${target.name}" is ${Math.round(target.box.width)} x ${Math.round(target.box.height)} px (below 24 x 24)`);
    }
    for (let j = i + 1; j < targets.length; j++) {
      const other = targets[j]!;
      if (overlaps(target.box, other.box)) {
        problems.push(`"${target.name}" overlaps "${other.name}"`);
      }
    }
  }
  expect(problems, label).toEqual([]);
}

/** axe for the shell only: the full WCAG A/AA set, and `target-size` run on its own so it is certain to have been evaluated. */
async function expectShellAxeClean(page: Page, selector: string, label: string): Promise<void> {
  const all = await new AxeBuilder({ page }).include(selector).withTags(AXE_TAGS).analyze();
  expect(all.violations.map((v) => `${label}: ${v.id} ${v.nodes.map((n) => n.target.join(" ")).join("; ")}`)).toEqual([]);
  const size = await new AxeBuilder({ page }).include(selector).withRules(["target-size"]).analyze();
  expect(size.violations.map((v) => `${label}: ${v.id} ${v.nodes.map((n) => n.target.join(" ")).join("; ")}`)).toEqual([]);
  expect([...size.passes, ...size.incomplete].some((rule) => rule.id === "target-size"), `${label}: axe evaluated target-size`).toBe(true);
}

/**
 * Tab moves through the shell's visible targets in DOM order; each shows the focus indicator (outline or box shadow) and is at least
 * partly inside the viewport. The first target is focused programmatically, so its focus is checked on the way back (Shift+Tab).
 */
async function expectKeyboardFocusVisible(page: Page, scope: Locator, label: string): Promise<void> {
  const count = await scope.evaluate((root) => {
    let order = 0;
    for (const element of Array.from(root.querySelectorAll<HTMLElement>("a[href], button"))) {
      element.removeAttribute("data-px-c14-3-order");
      const rect = element.getBoundingClientRect();
      if (rect.width > 2 && rect.height > 2 && getComputedStyle(element).visibility === "visible" && element.closest("[inert]") === null) {
        element.setAttribute("data-px-c14-3-order", String(order++));
      }
    }
    return order;
  });
  expect(count, `${label}: the shell has keyboard targets`).toBeGreaterThan(1);
  const focused = () =>
    page.evaluate(() => {
      const element = document.activeElement as HTMLElement | null;
      if (!element) {
        return { order: null, indicator: "none|0px|none", onScreen: false };
      }
      const style = getComputedStyle(element);
      const rect = element.getBoundingClientRect();
      const onScreen = rect.right > 0 && rect.bottom > 0 && rect.left < window.innerWidth && rect.top < window.innerHeight;
      return { order: element.getAttribute("data-px-c14-3-order"), indicator: `${style.outlineStyle}|${style.outlineWidth}|${style.boxShadow}`, onScreen };
    });
  await scope.locator('[data-px-c14-3-order="0"]').focus();
  for (let index = 1; index < count; index++) {
    await page.keyboard.press("Tab");
    const now = await focused();
    expect(now.order, `${label}: Tab reaches target ${index}`).toBe(String(index));
    expect(now.indicator, `${label}: target ${index} shows a focus indicator`).not.toBe("none|0px|none");
    expect(now.onScreen, `${label}: focused target ${index} is on screen`).toBe(true);
  }
  for (let index = count - 2; index >= 0; index--) {
    await page.keyboard.press("Shift+Tab");
  }
  const first = await focused();
  expect(first.order, `${label}: Shift+Tab returns to the first target`).toBe("0");
  expect(first.indicator, `${label}: the first target shows a focus indicator`).not.toBe("none|0px|none");
}

/** The security links and the Notifications link in `scope` never overlap; returns how many security links were visible there. */
async function expectSecurityLinksClearOfNotifications(scope: Locator, language: InterfaceLanguage, label: string): Promise<number> {
  const notifications = scope.getByRole("link", { name: new RegExp(`^${escapeRegExp(text(language, "shell.notifications.link"))}`) });
  await expect(notifications, `${label}: Notifications link`).toBeVisible();
  const notificationsBox = (await notifications.boundingBox())!;
  const navigation = scope.getByRole("navigation", { name: text(language, "shell.nav.primary") });
  if (!(await navigation.isVisible())) {
    return 0;
  }
  let shown = 0;
  for (const key of SECURITY_LINK_KEYS) {
    const link = navigation.getByRole("link", { name: text(language, key), exact: true });
    if ((await link.count()) === 0) {
      continue; // Audit needs audit.view, which this persona may not hold
    }
    await expect(link, `${label}: ${key}`).toBeVisible();
    const box = (await link.boundingBox())!;
    expect(overlaps(box, notificationsBox), `${label}: ${text(language, key)} overlaps Notifications`).toBe(false);
    shown++;
  }
  return shown;
}

/** Lets the shell's scroll, focus and menu handlers (each applied in the next animation frame) run. */
async function nextFrames(page: Page): Promise<void> {
  await page.evaluate(() => new Promise<void>((resolve) => requestAnimationFrame(() => requestAnimationFrame(() => resolve()))));
}

async function makeScrollable(page: Page): Promise<void> {
  await page.waitForLoadState("networkidle");
  await page.addStyleTag({ content: "main { min-height: 2400px; }" });
}

/** Scrolls until the compact bar is pinned (retrying while the router may still restore the scroll position). */
async function pinCompactBar(page: Page): Promise<Locator> {
  const compact = page.getByTestId("compact-header");
  await expect(async () => {
    await page.evaluate(() => window.scrollTo(0, 500));
    await expect(compact).toHaveAttribute("data-active", "true", { timeout: 1000 });
  }).toPass({ timeout: 15_000 });
  await expect.poll(async () => (await compact.boundingBox())?.y ?? -1).toBe(0); // its slide-in has finished
  return compact;
}

async function checkShell(page: Page, language: InterfaceLanguage, viewport: Viewport): Promise<void> {
  const at = `${language} @ ${viewport.name}`;

  // 1. The full header at the top of the page: logo, Notifications, account menu, then the wrapping primary navigation.
  const header = page.getByTestId("app-header");
  const compactBar = page.getByTestId("compact-header");
  await makeScrollable(page);
  await expect(header.getByRole("navigation", { name: text(language, "shell.nav.primary") })).toBeVisible();
  expect(await expectSecurityLinksClearOfNotifications(header, language, `${at} full header`), `${at}: security links in the full header`).toBeGreaterThanOrEqual(2);
  expectNoOverlappingTargets(await visibleTargets(header), `${at} full header`);
  await expectShellAxeClean(page, '[data-testid="app-header"]', `${at} full header`);
  // On a short screen (400% zoom) the full header is taller than the viewport: tabbing to its lower links scrolls the page, and the
  // header must stay expanded while it holds the focus (the focused link is never collapsed away).
  await expectKeyboardFocusVisible(page, header, `${at} full header`);
  await expect(compactBar).toHaveAttribute("data-active", "false");

  // The account menu opened from the full header after scrolling past the threshold: its content (in a portal outside the header)
  // takes the focus, yet the header stays expanded while the menu is open, and Escape returns the focus to its live trigger.
  const account = header.getByRole("button", { name: messagePattern(language, "shell.menu.account") });
  await account.focus();
  await page.evaluate(() => window.scrollTo(0, 500));
  await nextFrames(page);
  await expect(compactBar, `${at}: header kept while its trigger has the focus`).toHaveAttribute("data-active", "false");
  await page.keyboard.press("Enter");
  const accountMenu = page.getByRole("menu");
  await expect(accountMenu).toBeVisible();
  await nextFrames(page);
  await expect(compactBar, `${at}: header kept while its menu is open`).toHaveAttribute("data-active", "false");
  await expect(header).not.toHaveAttribute("inert");
  await page.keyboard.press("Escape");
  await expect(accountMenu).toHaveCount(0);
  await expect(account, `${at}: focus returns to the account menu trigger`).toBeFocused();
  await nextFrames(page);
  await expect(header).not.toHaveAttribute("inert");
  await expect(account).toBeFocused();

  // 2. The pinned compact bar after scrolling, once focus has left the full header.
  await page.evaluate(() => (document.activeElement as HTMLElement | null)?.blur());
  const compact = await pinCompactBar(page);
  const inline = await expectSecurityLinksClearOfNotifications(compact, language, `${at} compact bar`);
  expectNoOverlappingTargets(await visibleTargets(compact), `${at} compact bar`);
  await expectShellAxeClean(page, '[data-testid="compact-header"]', `${at} compact bar`);
  await expectKeyboardFocusVisible(page, compact, `${at} compact bar`);

  if (inline === 0) {
    // The links did not fit (or the screen is narrower than xl): the Menu button offers every destination, security ones included.
    const menuButton = compact.getByRole("button", { name: text(language, "shell.menu.main") });
    await expect(menuButton).toBeVisible();
    await menuButton.focus();
    await page.keyboard.press("Enter");
    const menu = page.getByRole("menu");
    await expect(menu).toBeVisible();
    for (const key of ["shell.nav.securityHome", "shell.nav.securityIncidents"]) {
      await expect(menu.getByRole("menuitem", { name: text(language, key), exact: true }), `${at}: ${key} in the Menu`).toBeVisible();
    }
    const items = await menu.getByRole("menuitem").all();
    const boxes: Target[] = [];
    for (const item of items) {
      if (await item.isVisible()) {
        boxes.push({ name: (await item.innerText()).trim(), box: (await item.boundingBox())! });
      }
    }
    expectNoOverlappingTargets(boxes, `${at} compact Menu`);
    await page.keyboard.press("Escape");
    await expect(menu).toHaveCount(0);
    await expect(menuButton).toBeFocused();
  }
}

for (const language of ["en", "fr"] as const) {
  test.describe(`PX-C14-3 shell navigation targets (${language})`, () => {
    for (const viewport of VIEWPORTS) {
      test(`a Security Administrator's navigation targets do not overlap at ${viewport.name} (${language}): bounding boxes, axe target-size, keyboard focus`, async ({ browser }) => {
        test.setTimeout(180_000);
        const session = await personaSession(browser, "security", { locale: "en-CA", viewport: { width: viewport.width, height: viewport.height } });
        try {
          await setLanguagePreference(session.api, "Explicit", language);
          await openPage(session.page, "/app/organization");
          await expectInterfaceLanguage(session.page, language);
          await checkShell(session.page, language, viewport);
        } finally {
          await setLanguagePreference(session.api, "OrganizationDefault").catch(() => undefined);
          await session.context.close();
        }
      });
    }
  });
}
