import AxeBuilder from "@axe-core/playwright";
import { expect, type APIResponse, type Browser, type BrowserContext, type Locator, type Page } from "@playwright/test";
import { englishOnlyTexts, frenchOnlyTexts, interfaceCatalogs, messagePattern, normalizeSpace } from "./c14-catalogs";
import { assertVerifiedOrigin } from "./isolation";
import type { Persona } from "./support";

/**
 * Phase C14 browser-test support (English/French interface, form display languages). Every helper here is language-independent:
 * it uses routes, roles, `data-*` hooks and ids, never interface wording, so the same helper works in English and in French. The
 * texts a spec needs come from the catalogs (`c14-catalogs.ts`). Runs only on the isolated Testing stack (the Playwright config and
 * global setup refuse anything else; `signInAs` refuses an origin the global setup did not verify).
 */

export const run = Date.now().toString(36);

/** 320/768/1440 px and the 200%/400% zoom equivalents of the PB-14 standard (same CSS viewports as pb14-accessibility.spec.ts). */
export const VIEWPORTS = [
  { name: "1440 desktop", width: 1440, height: 900 },
  { name: "768 tablet", width: 768, height: 1024 },
  { name: "320 phone", width: 320, height: 720 },
  { name: "200% zoom (720 css px)", width: 720, height: 600 },
  { name: "400% zoom (320x256 css px)", width: 320, height: 256 },
] as const;

export type Viewport = (typeof VIEWPORTS)[number];

export type Json = Record<string, unknown>;

async function ok(response: APIResponse): Promise<Json> {
  expect(response.ok(), `${response.url()} → ${response.status()}: ${await response.text()}`).toBe(true);
  return response.status() === 204 ? {} : ((await response.json()) as Json);
}

/** The signed-in persona's own session (cookie + CSRF token), exactly as the SPA calls the API. */
export async function apiAs(page: Page) {
  const session = (await (await page.request.get("/api/v1/session")).json()) as { csrfToken: string };
  const headers = (extra: Record<string, string> = {}) => ({ "X-CSRF-Token": session.csrfToken, "Idempotency-Key": `e2e-c14-${run}-${Math.random().toString(36).slice(2)}`, ...extra });
  return {
    get: async (path: string) => ok(await page.request.get(path)),
    post: async (path: string, data: unknown) => ok(await page.request.post(path, { data, headers: headers() })),
    put: async (path: string, data: unknown, extra: Record<string, string> = {}) => ok(await page.request.put(path, { data, headers: headers(extra) })),
  };
}

export type Api = Awaited<ReturnType<typeof apiAs>>;

/**
 * Signs a persona in through the development login, in whatever language the page renders: the persona button's accessible name
 * ends in "(<key>)" in every language, and success is the dashboard route with its level-1 heading.
 */
export async function signInAs(page: Page, persona: Persona): Promise<void> {
  await page.goto("/login");
  assertVerifiedOrigin(page.url());
  await page.getByRole("button", { name: new RegExp("\\(" + persona + "\\)$") }).click();
  await page.waitForURL(/\/app\/dashboard/);
  await expect(page.getByRole("heading", { level: 1 }).first()).toBeVisible();
}

export type PersonaSession = { context: BrowserContext; page: Page; api: Api };

/** A persona in its own browser context (own cookies; `locale` sets `navigator.languages` for BrowserDefault checks). */
export async function personaSession(browser: Browser, persona: Persona, options: { locale?: string; viewport?: { width: number; height: number } } = {}): Promise<PersonaSession> {
  const context = await browser.newContext({ locale: options.locale ?? "en-CA", viewport: options.viewport ?? { width: 1440, height: 900 } });
  const page = await context.newPage();
  await signInAs(page, persona);
  return { context, page, api: await apiAs(page) };
}

export type LanguageMode = "OrganizationDefault" | "BrowserDefault" | "Explicit";

/** Sets the persona's language preference through `PUT /api/v1/me/preferences` (If-Match revision), keeping the other settings. */
export async function setLanguagePreference(api: Api, mode: LanguageMode, languageCode: string | null = null): Promise<void> {
  const current = await api.get("/api/v1/me/preferences");
  await api.put(
    "/api/v1/me/preferences",
    {
      timeZonePreferenceMode: current["timeZonePreferenceMode"],
      ianaTimeZoneId: current["ianaTimeZoneId"],
      dateFormatPreferenceMode: current["dateFormatPreferenceMode"],
      dateFormatPresetKey: current["dateFormatPresetKey"],
      numberFormatPreferenceMode: current["numberFormatPreferenceMode"],
      numberFormatPresetKey: current["numberFormatPresetKey"],
      languagePreferenceMode: mode,
      languageCode: mode === "Explicit" ? languageCode : null,
    },
    { "If-Match": `"${String(current["preferenceRevision"])}"` },
  );
}

export async function languagePreference(api: Api): Promise<{ mode: string; code: string | null }> {
  const current = await api.get("/api/v1/me/preferences");
  return { mode: String(current["languagePreferenceMode"]), code: (current["languageCode"] as string | null) ?? null };
}

/** The organization's default language (owner only): `PUT /api/v1/organization/settings` with If-Match, other defaults kept. */
export async function setOrganizationLanguage(ownerApi: Api, languageCode: string): Promise<void> {
  const settings = await ownerApi.get("/api/v1/organization/settings");
  if (settings["defaultLanguageCode"] === languageCode) {
    return;
  }
  await ownerApi.put(
    "/api/v1/organization/settings",
    {
      defaultCountryCode: settings["defaultCountryCode"],
      defaultIanaTimeZoneId: settings["defaultIanaTimeZoneId"],
      defaultLanguageCode: languageCode,
      defaultDateFormatPresetKey: settings["defaultDateFormatPresetKey"],
      defaultNumberFormatPresetKey: settings["defaultNumberFormatPresetKey"],
      // C14b: the save is a catalogue-head command; the other validated heads are expected at their current revisions.
      expectedHeadRevisions: Object.fromEntries(Object.entries((settings["headRevisions"] as Record<string, number> | undefined) ?? {}).filter(([key]) => key !== "ORGANIZATION_DEFAULTS")),
    },
    { "If-Match": `"${String(((settings["headRevisions"] as Record<string, number> | undefined) ?? {})["ORGANIZATION_DEFAULTS"] ?? settings["organizationSettingRevision"])}"` },
  );
}

/** Opens a page and waits for its level-1 heading and for loading indicators in `main` to settle (bounded; never fails on them). */
export async function openPage(page: Page, path: string): Promise<void> {
  await page.goto(path);
  await expect(page.getByRole("heading", { level: 1 }).first()).toBeVisible({ timeout: 60_000 });
  await settle(page);
}

export async function settle(page: Page): Promise<void> {
  await expect
    .poll(async () => page.locator('main [aria-busy="true"]').count(), { timeout: 15_000 })
    .toBe(0)
    .catch(() => undefined);
}

/** The rendered interface language: `<html lang>` (and `dir="ltr"`, the interface never mirrors). */
export async function expectInterfaceLanguage(page: Page, language: "en" | "fr"): Promise<void> {
  await expect(page.locator("html")).toHaveAttribute("lang", language, { timeout: 15_000 });
  const dir = await page.locator("html").getAttribute("dir");
  expect(dir === null || dir === "ltr", `<html dir> is ${dir}`).toBe(true);
}

/**
 * AC-C14-01/03: no English catalog text is shown where French exists. Scans visible text, and the text attributes `aria-label`,
 * `title`, `placeholder` and `alt`, of everything in `root` whose language (nearest `lang`) is French — form content
 * (`[data-form-language]`), bidi-isolated user data (`bdi`, `[dir=auto]`) and text explicitly marked in another language (an English
 * fallback, a native language name) are skipped. Reports each English text with the element it was found in.
 */
export async function expectNoEnglishInterfaceText(page: Page, label: string, root: Locator = page.locator("body")): Promise<void> {
  await expectNoOtherLanguageText(root, "fr", `${label}: English interface text on a French page`);
}

/**
 * The mirror for English pages (AC-C14-15 English matrix): no French catalog text where the English one exists, with the same skips
 * (form content, bidi-isolated user data, text explicitly marked in another language such as a native language name).
 */
export async function expectNoFrenchInterfaceText(page: Page, label: string, root: Locator = page.locator("body")): Promise<void> {
  await expectNoOtherLanguageText(root, "en", `${label}: French interface text on an English page`);
}

async function expectNoOtherLanguageText(root: Locator, pageLanguage: "en" | "fr", message: string): Promise<void> {
  const candidates = [...(pageLanguage === "fr" ? englishOnlyTexts() : frenchOnlyTexts())];
  const found = await root.evaluate((element, input: { candidates: string[]; pageLanguage: string }) => {
    const set = new Set(input.candidates);
    const normalize = (value: string) => value.replace(/[\s  ]+/g, " ").trim();
    const skip = (node: Element | null): boolean => {
      if (!node) {
        return true;
      }
      if (node.closest("script,style,noscript,template,[data-form-language],bdi,[dir=auto],input,textarea,select,option,[data-c14-ignore]")) {
        return true;
      }
      const marked = node.closest("[lang]");
      if (marked && !(marked.getAttribute("lang") ?? "").toLowerCase().startsWith(input.pageLanguage)) {
        return true;
      }
      return !node.checkVisibility({ visibilityProperty: true });
    };
    const hits = new Set<string>();
    const describe = (node: Element) => `${node.tagName.toLowerCase()}${node.id ? "#" + node.id : ""}`;
    const walker = document.createTreeWalker(element, NodeFilter.SHOW_TEXT);
    for (let node = walker.nextNode(); node; node = walker.nextNode()) {
      const parent = node.parentElement;
      const value = normalize(node.textContent ?? "");
      if (!value || skip(parent)) {
        continue;
      }
      if (set.has(value)) {
        hits.add(`"${value}" in ${describe(parent!)}`);
      }
      const whole = normalize(parent!.textContent ?? "");
      if (whole !== value && set.has(whole)) {
        hits.add(`"${whole}" in ${describe(parent!)}`);
      }
    }
    for (const node of Array.from(element.querySelectorAll("[aria-label],[title],[placeholder],[alt]"))) {
      if (node.closest("[data-form-language],bdi,[dir=auto],[data-c14-ignore]") || !node.checkVisibility()) {
        continue;
      }
      const marked = node.closest("[lang]");
      if (marked && !(marked.getAttribute("lang") ?? "").toLowerCase().startsWith(input.pageLanguage)) {
        continue;
      }
      for (const attribute of ["aria-label", "title", "placeholder", "alt"]) {
        const value = normalize(node.getAttribute(attribute) ?? "");
        if (value && set.has(value)) {
          hits.add(`${attribute}="${value}" on ${describe(node)}`);
        }
      }
    }
    return [...hits];
  }, { candidates, pageLanguage });
  expect(found, message).toEqual([]);
}

/** French interface: `<html lang="fr">` and no English catalog text. */
export async function expectFrenchPage(page: Page, label: string): Promise<void> {
  await expectInterfaceLanguage(page, "fr");
  await expectNoEnglishInterfaceText(page, label);
}

/** axe-core WCAG 2.0/2.1/2.2 A and AA (as pb14-accessibility.spec.ts and the Console specs), optionally scoped. */
export async function expectAxeClean(page: Page, label: string, include?: string): Promise<void> {
  const builder = new AxeBuilder({ page }).withTags(["wcag2a", "wcag2aa", "wcag21a", "wcag21aa", "wcag22aa"]);
  const results = await (include ? builder.include(include) : builder).analyze();
  expect(results.violations.map((v) => `${label}: ${v.id} (${v.impact}) ${v.nodes.map((n) => n.target.join(" ")).slice(0, 3).join("; ")}`)).toEqual([]);
}

export async function expectNoHorizontalScroll(page: Page, label: string): Promise<void> {
  const result = await page.evaluate(() => {
    const viewport = document.documentElement.clientWidth;
    const overflow = document.documentElement.scrollWidth - viewport;
    if (overflow <= 1) {
      return { overflow, culprits: [] as string[] };
    }
    // Name the deepest elements that extend past the viewport (outside horizontally scrollable containers), so a failure says where.
    const culprits: string[] = [];
    for (const element of Array.from(document.body.querySelectorAll<HTMLElement>("*"))) {
      const box = element.getBoundingClientRect();
      if (box.right <= viewport + 1 || box.width === 0 || !element.checkVisibility({ visibilityProperty: true })) {
        continue;
      }
      if (Array.from(element.children).some((child) => (child as HTMLElement).getBoundingClientRect().right > viewport + 1)) {
        continue;
      }
      const name = `${element.tagName.toLowerCase()}${element.id ? "#" + element.id : ""}${typeof element.className === "string" && element.className ? "." + element.className.trim().split(/\s+/).slice(0, 4).join(".") : ""}`;
      culprits.push(`${name} "${(element.textContent ?? "").replace(/\s+/g, " ").trim().slice(0, 60)}" right=${Math.round(box.right)}`);
      if (culprits.length >= 5) {
        break;
      }
    }
    return { overflow, culprits };
  });
  expect(result.overflow, `${label}: horizontal page scroll; elements past the ${await page.evaluate(() => document.documentElement.clientWidth)} px viewport: ${result.culprits.join(" | ")}`).toBeLessThanOrEqual(1);
}

/**
 * Translation expansion (AC-C14-15, §2 invariant 8; WP-0 §3.8): no text is clipped or overlaps.
 * - Any element that clips its overflow (overflow-x/-y hidden or clip, or text-overflow ellipsis) and whose content is larger than
 *   its box is reported when a text of it actually extends outside the box — unless the element (or an ancestor) carries the full
 *   text as its accessible name (`title` or `aria-label` equal to the text).
 * - Text in a grid cell must stay within its cell: text whose box crosses the cell's edge runs into the neighbouring cell.
 * - Headings, controls, labels and navigation links must not end past the viewport (outside a horizontally scrollable container).
 * Visually hidden text (`.sr-only`, boxes of 1 px or less), `aria-hidden` content and `[data-c14-ignore]` are skipped.
 */
export async function expectNoClippedText(page: Page, label: string): Promise<void> {
  const clipped = await page.evaluate(() => {
    const viewport = document.documentElement.clientWidth;
    const problems = new Set<string>();
    const normalize = (value: string) => value.replace(/\s+/g, " ").trim();
    const hidden = (element: Element): boolean => {
      if (element.closest("[aria-hidden=true],[data-c14-ignore],.sr-only,script,style,noscript,template")) {
        return true;
      }
      const box = element.getBoundingClientRect();
      return box.width <= 1 || box.height <= 1 || !element.checkVisibility({ visibilityProperty: true });
    };
    const textRects = (root: Element): Array<{ text: string; rect: DOMRect; parent: Element }> => {
      const result: Array<{ text: string; rect: DOMRect; parent: Element }> = [];
      const walker = document.createTreeWalker(root, NodeFilter.SHOW_TEXT);
      for (let node = walker.nextNode(); node; node = walker.nextNode()) {
        const text = normalize(node.textContent ?? "");
        if (!text || !node.parentElement || hidden(node.parentElement)) {
          continue;
        }
        const range = document.createRange();
        range.selectNodeContents(node);
        for (const rect of Array.from(range.getClientRects())) {
          if (rect.width > 0.5 && rect.height > 0.5) {
            result.push({ text, rect, parent: node.parentElement });
          }
        }
      }
      return result;
    };
    const describe = (element: Element) => `${element.tagName.toLowerCase()}${element.id ? "#" + element.id : ""}`;
    const fullTextNamed = (element: HTMLElement, text: string): boolean => {
      for (let current: HTMLElement | null = element; current && current !== document.body; current = current.parentElement) {
        if (normalize(current.getAttribute("title") ?? "") === text || normalize(current.getAttribute("aria-label") ?? "") === text) {
          return true;
        }
      }
      return false;
    };

    for (const element of Array.from(document.body.querySelectorAll<HTMLElement>("*"))) {
      if (hidden(element)) {
        continue;
      }
      const style = getComputedStyle(element);
      const box = element.getBoundingClientRect();

      // 1. Clipping containers that cut text.
      const clipsX = ["hidden", "clip"].includes(style.overflowX) || style.textOverflow === "ellipsis";
      const clipsY = ["hidden", "clip"].includes(style.overflowY);
      const overflowsX = clipsX && element.scrollWidth > element.clientWidth + 1;
      const overflowsY = clipsY && element.scrollHeight > element.clientHeight + 1;
      if (overflowsX || overflowsY) {
        const text = normalize(element.textContent ?? "");
        if (text && !fullTextNamed(element, text)) {
          const left = box.left + element.clientLeft;
          const top = box.top + element.clientTop;
          const right = left + element.clientWidth;
          const bottom = top + element.clientHeight;
          for (const piece of textRects(element)) {
            const outX = overflowsX && (piece.rect.right > right + 1 || piece.rect.left < left - 1);
            const outY = overflowsY && (piece.rect.bottom > bottom + 1 || piece.rect.top < top - 1);
            if (outX || outY) {
              problems.add(`"${piece.text.slice(0, 50)}" is clipped by ${describe(element)} (${element.scrollWidth}x${element.scrollHeight} > ${element.clientWidth}x${element.clientHeight})`);
              break;
            }
          }
        }
      }

      // 2. Text that runs out of its grid cell into the neighbouring cell.
      const parent = element.parentElement;
      if (parent && getComputedStyle(parent).display.includes("grid") && style.overflowX === "visible") {
        // Text inside a scrolling or clipping descendant of the cell is checked by that descendant (rule 1), not here.
        const throughClip = (from: Element): boolean => {
          for (let current: Element | null = from; current && current !== element; current = current.parentElement) {
            if (getComputedStyle(current).overflowX !== "visible") {
              return true;
            }
          }
          return false;
        };
        for (const piece of textRects(element)) {
          if ((piece.rect.right > box.right + 1 || piece.rect.left < box.left - 1) && !throughClip(piece.parent)) {
            problems.add(`"${piece.text.slice(0, 50)}" crosses the edge of its grid cell ${describe(element)}`);
            break;
          }
        }
      }
    }

    // 3. Headings, controls and navigation past the viewport.
    const selector = "main h1, main h2, main h3, main button, main a, main label, main legend, main th, main [role=tab], header button, header a, nav a";
    for (const element of Array.from(document.querySelectorAll<HTMLElement>(selector))) {
      if (hidden(element)) {
        continue;
      }
      const text = normalize(element.textContent ?? "");
      const box = element.getBoundingClientRect();
      const scrollable = element.closest("[data-scroll-container], .overflow-x-auto, [role=table], table, [role=tablist]");
      if (text && !scrollable && box.right > viewport + 1) {
        problems.add(`"${text.slice(0, 50)}" ends at ${Math.round(box.right)} px (viewport ${viewport})`);
      }
    }
    return [...problems];
  });
  expect(clipped, `${label}: clipped text`).toEqual([]);
}

/**
 * Interface text inside a form region (M1, AC-C14-05): texts of the interface catalogs that the renderer places inside the form
 * content region — the required marker, the dropdown placeholder, repeating-entry controls and their accessible names — carry the
 * interface language, not the form language. Returns how many such texts were found (callers assert there is at least one).
 */
export async function expectInterfaceTextMarkedInRegion(region: Locator, interfaceLanguage: "en" | "fr", label: string): Promise<number> {
  const messages = interfaceCatalogs()[interfaceLanguage];
  const literals: string[] = [];
  const patterns: string[] = [];
  for (const [key, message] of messages) {
    if (!key.startsWith("ui.") && !key.startsWith("formRenderer.")) {
      continue;
    }
    for (const value of typeof message === "string" ? [message] : Object.values(message)) {
      if (!/\p{L}.*\p{L}.*\p{L}/u.test(value.replace(/\{\w+\}/g, ""))) {
        continue; // e.g. "{title} {number}": no interface words of its own
      }
      if (value.includes("{")) {
        patterns.push(messagePattern(interfaceLanguage, key).source);
      } else {
        literals.push(normalizeSpace(value));
      }
    }
  }
  const result = await region.evaluate(
    (root, input: { literals: string[]; patterns: string[]; language: string }) => {
      const set = new Set(input.literals);
      const regexes = input.patterns.map((source) => new RegExp(source));
      const matches = (value: string) => set.has(value) || regexes.some((regex) => regex.test(value));
      const normalize = (value: string) => value.replace(/[\s  ]+/g, " ").trim();
      const wrong: string[] = [];
      let found = 0;
      const check = (element: Element, value: string, where: string) => {
        if (!value || !matches(value)) {
          return;
        }
        found++;
        const lang = element.closest("[lang]")?.getAttribute("lang") ?? "";
        if (lang !== input.language) {
          wrong.push(`${where} "${value}" has lang="${lang}"`);
        }
      };
      const walker = document.createTreeWalker(root, NodeFilter.SHOW_TEXT);
      for (let node = walker.nextNode(); node; node = walker.nextNode()) {
        if (node.parentElement && !node.parentElement.closest("input,textarea,[dir=auto],bdi")) {
          check(node.parentElement, normalize(node.textContent ?? ""), "text");
        }
      }
      for (const element of Array.from(root.querySelectorAll("[aria-label],[placeholder],[title]"))) {
        for (const attribute of ["aria-label", "placeholder", "title"]) {
          check(element, normalize(element.getAttribute(attribute) ?? ""), attribute);
        }
      }
      return { found, wrong };
    },
    { literals, patterns, language: interfaceLanguage },
  );
  expect(result.wrong, `${label}: interface text inside the form region without the interface language`).toEqual([]);
  return result.found;
}

/** Every check of a page at one size: language, no English left, axe, no horizontal scroll, no clipped text. */
export async function expectFrenchPageAt(page: Page, label: string): Promise<void> {
  await expectFrenchPage(page, label);
  await expectAxeClean(page, label);
  await expectNoHorizontalScroll(page, label);
  await expectNoClippedText(page, label);
}

/** The English counterpart (AC-C14-15): `<html lang="en">`, no French catalog text left, axe, no horizontal scroll, no clipped text. */
export async function expectEnglishPageAt(page: Page, label: string): Promise<void> {
  await expectInterfaceLanguage(page, "en");
  await expectNoFrenchInterfaceText(page, label);
  await expectAxeClean(page, label);
  await expectNoHorizontalScroll(page, label);
  await expectNoClippedText(page, label);
}

/** The full check of a page at one size in either interface language. */
export async function expectPageAt(page: Page, language: "en" | "fr", label: string): Promise<void> {
  await (language === "fr" ? expectFrenchPageAt(page, label) : expectEnglishPageAt(page, label));
}

/** The form content region (`[data-form-language]`, carrying `lang`/`dir` of the form display language). */
export function formRegion(page: Page): Locator {
  return page.locator("[data-form-language]").first();
}

/** The `lang` that applies to the element holding `text` (nearest ancestor-or-self with `lang`). */
export async function languageOf(locator: Locator): Promise<{ lang: string | null; dir: string | null }> {
  return locator.evaluate((element) => {
    const marked = element.closest("[lang]");
    const directed = element.closest("[dir]");
    return { lang: marked?.getAttribute("lang") ?? null, dir: directed?.getAttribute("dir") ?? null };
  });
}

/** Whether the element (or an ancestor up to the form region) is bidi-isolated (`<bdi>` or `dir="auto"`). */
export async function isBidiIsolated(locator: Locator): Promise<boolean> {
  return locator.evaluate((element) => element.closest("bdi, [dir=auto]") !== null || (element instanceof HTMLInputElement && element.dir === "auto") || (element instanceof HTMLTextAreaElement && element.dir === "auto"));
}

/**
 * Computed inline spacing of every visible element in a form region (AC-C14-18 logical spacing), classified by the side it is on
 * relative to each element's own inline direction: an element whose physical left margin, padding or border is larger than its right
 * one has inline-START spacing in a left-to-right element and inline-END spacing in a right-to-left one (and the reverse). Each entry is
 * `<property>:<difference in px>`; the lists are sorted, so a left-to-right form and its right-to-left mirror give EQUAL lists, while a
 * physical `ml-*`/`pl-*` in the right-to-left form shows up on the wrong side. `physicalAlignment` lists elements whose computed
 * `text-align` is a physical `left` or `right` (logical `start`/`end` mirror with the direction).
 */
export async function inlineSpacing(region: Locator): Promise<{ start: string[]; end: string[]; physicalAlignment: string[] }> {
  return region.evaluate((root) => {
    const start: string[] = [];
    const end: string[] = [];
    const physicalAlignment: string[] = [];
    for (const element of [root, ...Array.from(root.querySelectorAll<HTMLElement>("*"))]) {
      if (!element.checkVisibility({ visibilityProperty: true }) || element.closest(".sr-only")) {
        continue;
      }
      const style = getComputedStyle(element);
      const rtl = style.direction === "rtl";
      const pairs: Array<[string, string, string]> = [
        ["margin", style.marginLeft, style.marginRight],
        ["padding", style.paddingLeft, style.paddingRight],
        ["border", style.borderLeftWidth, style.borderRightWidth],
      ];
      for (const [property, leftValue, rightValue] of pairs) {
        const left = parseFloat(leftValue) || 0;
        const right = parseFloat(rightValue) || 0;
        if (Math.abs(left - right) < 0.5) {
          continue;
        }
        const entry = `${property}:${Math.abs(left - right).toFixed(1)}`;
        // Physical left is the inline start of a left-to-right element and the inline end of a right-to-left one.
        ((left > right) !== rtl ? start : end).push(entry);
      }
      if (/(^|-)(left|right)$/.test(style.textAlign)) {
        physicalAlignment.push(`${element.tagName.toLowerCase()} text-align:${style.textAlign}`);
      }
    }
    return { start: start.sort(), end: end.sort(), physicalAlignment };
  });
}

/** Presses Tab until `target` has focus (bounded); fails if the keyboard never reaches it. */
export async function tabTo(page: Page, target: Locator, maximum = 80): Promise<void> {
  const handle = await target.elementHandle();
  for (let i = 0; i < maximum; i++) {
    if (await page.evaluate((element) => document.activeElement === element, handle)) {
      return;
    }
    await page.keyboard.press("Tab");
  }
  throw new Error("the keyboard never reached the target element with Tab");
}

/** The tab sequence inside `region`: focusable elements in DOM order vs the order Tab visits them (AC-C14-18: equal, also in RTL). */
export async function expectTabOrderEqualsDomOrder(page: Page, region: Locator, label: string): Promise<void> {
  const count = await region.evaluate((element) => {
    const focusable = Array.from(element.querySelectorAll<HTMLElement>("a[href], button:not([disabled]), input:not([disabled]):not([type=hidden]), select:not([disabled]), textarea:not([disabled]), [tabindex]:not([tabindex='-1'])")).filter((node) => {
      // Not in the Tab sequence: tabindex -1 (e.g. the visually hidden native <select> a custom dropdown keeps for forms), hidden,
      // aria-hidden or visually hidden (1 px) elements.
      const box = node.getBoundingClientRect();
      return node.tabIndex >= 0 && box.width > 1 && box.height > 1 && getComputedStyle(node).visibility !== "hidden" && !node.closest("[inert],[aria-hidden=true]");
    });
    // Radio groups take one Tab stop: keep the first radio of each name.
    const seen = new Set<string>();
    let index = 0;
    for (const node of focusable) {
      if (node instanceof HTMLInputElement && node.type === "radio") {
        if (seen.has(node.name)) {
          continue;
        }
        seen.add(node.name);
      }
      node.setAttribute("data-c14-dom-order", String(index++));
    }
    return index;
  });
  expect(count, `${label}: focusable elements in the form region`).toBeGreaterThan(1);
  await region.locator('[data-c14-dom-order="0"]').focus();
  const visited: number[] = [0];
  for (let i = 1; i < count; i++) {
    await page.keyboard.press("Tab");
    const order = await page.evaluate(() => document.activeElement?.closest("[data-c14-dom-order]")?.getAttribute("data-c14-dom-order") ?? "outside");
    if (order === "outside") {
      break;
    }
    visited.push(Number(order));
  }
  expect(visited, `${label}: Tab order`).toEqual(Array.from({ length: visited.length }, (_, i) => i));
  expect(visited.length, `${label}: Tab reached every control`).toBe(count);
}

/** Chooses a value in a native `<select>` or a Radix combobox, by option value (native) or accessible name (both). */
export async function choose(page: Page, control: Locator, option: { value?: string; name: RegExp }): Promise<void> {
  const tag = await control.evaluate((element) => element.tagName);
  if (tag === "SELECT") {
    if (option.value !== undefined) {
      await control.selectOption({ value: option.value });
    } else {
      const label = await control.locator("option").filter({ hasText: option.name }).first().textContent();
      await control.selectOption({ label: label ?? "" });
    }
    return;
  }
  await control.click();
  await page.getByRole("option", { name: option.name }).first().click();
}

// ---------------------------------------------------------------------------------------------------------------------------------
// Synthetic multilingual forms (layout schema v3, docs/dynamic-forms/layout-schema-v3.md), created through the business API by the
// designer persona and used by the clerk persona. Names are unique per run (the dev-seed organization is shared across specs).

export type TextMap = Record<string, { text: string }>;
export const textMap = (texts: Record<string, string>): TextMap => Object.fromEntries(Object.entries(texts).map(([language, text]) => [language, { text }]));

export type FieldSpec = {
  key: string;
  name: string;
  type: "String" | "Option" | "Date" | "Integer";
  control?: string;
  span?: number;
  required?: boolean;
  helpText?: string;
  options?: Array<{ key: string; text: string; translations?: Record<string, string> }>;
  /** Per language: label / help text translations. */
  translations?: Record<string, { label?: string; helpText?: string }>;
};

export type FormSpec = {
  name: string;
  sourceLanguage: string;
  title: string;
  titleTranslations?: Record<string, string>;
  sectionTitle: string;
  sectionTranslations?: Record<string, string>;
  fields: FieldSpec[];
  /** Form-name translations (`/name-translations`), per language. */
  nameTranslations?: Record<string, string>;
  /**
   * Related-form lists (AC-C14-10): each defines a relationship to an existing child form (`POST …/relationships`) and places a
   * `relatedFormList` element after the fields, with its label and per-language label translations.
   */
  relatedLists?: Array<{ key: string; name: string; childFormDefinitionId: string; label: string; translations?: Record<string, string> }>;
};

export type CreatedForm = { formDefinitionId: string; fieldIds: Record<string, string>; optionIds: Record<string, Record<string, string>>; relationshipIds: Record<string, string> };

export async function userIdOf(api: Api, displayName: RegExp): Promise<string> {
  const users = (await api.get("/api/v1/users")) as unknown as Array<{ userId: string; displayName: string }>;
  const id = users.find((user) => displayName.test(user.displayName))?.userId;
  expect(id, `directory user ${displayName}`).toBeTruthy();
  return id!;
}

/** Creates, lays out (v3, with translations) and publishes a form; `formUserIds` may create records with it. */
export async function createMultilingualForm(designer: Api, spec: FormSpec, formUserIds: string[]): Promise<CreatedForm> {
  const created = await designer.post("/api/v1/form-definitions/designer", { formDefinitionName: spec.name, formDefinitionDescription: `synthetic C14 ${run}`, formUserUserIds: formUserIds, formUserTeamIds: [] });
  const formDefinitionId = (created["summary"] as Json)["formDefinitionId"] as string;
  const fieldIds: Record<string, string> = {};
  const optionIds: Record<string, Record<string, string>> = {};
  const elements: Json[] = [];
  for (const field of spec.fields) {
    const added = await designer.post(`/api/v1/form-definitions/${formDefinitionId}/fields`, {
      fieldKey: field.key,
      fieldDisplayName: field.name,
      fieldDescription: "",
      fieldDataType: field.type,
      options: field.options ? field.options.map((option) => ({ optionKey: option.key, optionDisplayText: option.text })) : null,
    });
    const id = added["fieldDefinitionId"] as string;
    fieldIds[field.key] = id;
    const element: Json = {
      kind: "field",
      fieldDefinitionId: id,
      control: field.control ?? (field.type === "Option" ? "select" : field.type === "Date" ? "date" : field.type === "Integer" ? "number" : "text"),
      label: field.name,
      required: field.required ?? false,
      layout: { columnSpan: field.span ?? 2, startOnNewRow: false },
      validation: {},
    };
    if (field.helpText) {
      element["helpText"] = field.helpText;
    }
    if (field.translations) {
      element["translations"] = Object.fromEntries(
        Object.entries(field.translations).map(([language, texts]) => [language, { ...(texts.label ? { label: { text: texts.label } } : {}), ...(texts.helpText ? { helpText: { text: texts.helpText } } : {}) }]),
      );
    }
    if (field.options) {
      const catalog = added["options"] as Array<{ fieldOptionId: string; optionKey: string; optionDisplayText: string }>;
      optionIds[field.key] = Object.fromEntries(catalog.map((option) => [option.optionKey, option.fieldOptionId]));
      element["options"] = catalog.map((option, index) => ({ fieldOptionId: option.fieldOptionId, optionKey: option.optionKey, label: option.optionDisplayText, sortOrder: index + 1, isActive: true }));
      const optionTranslations: Json = {};
      for (const option of field.options) {
        if (option.translations) {
          optionTranslations[optionIds[field.key]![option.key]!] = textMap(option.translations);
        }
      }
      if (Object.keys(optionTranslations).length > 0) {
        element["optionTranslations"] = optionTranslations;
      }
    }
    elements.push(element);
  }
  const relationshipIds: Record<string, string> = {};
  for (const list of spec.relatedLists ?? []) {
    const relationship = await designer.post(`/api/v1/form-definitions/${formDefinitionId}/relationships`, { childFormDefinitionId: list.childFormDefinitionId, relationshipDefinitionKey: list.key, relationshipDisplayName: list.name, minimumChildCount: 0, maximumChildCount: 10 });
    const id = relationship["formRelationshipDefinitionId"] as string;
    relationshipIds[list.key] = id;
    elements.push({
      kind: "relatedFormList",
      formRelationshipDefinitionId: id,
      label: list.label,
      layout: { columnSpan: 4, startOnNewRow: true },
      summaryFieldKeys: [],
      ...(list.translations ? { translations: Object.fromEntries(Object.entries(list.translations).map(([language, text]) => [language, { label: { text } }])) } : {}),
    });
  }
  const layout: Json = {
    layoutSchemaVersion: 3,
    sourceLanguage: spec.sourceLanguage,
    title: spec.title,
    sections: [{ sectionKey: "main", title: spec.sectionTitle, gridColumns: 4, elements, ...(spec.sectionTranslations ? { translations: Object.fromEntries(Object.entries(spec.sectionTranslations).map(([language, title]) => [language, { title: { text: title } }])) } : {}) }],
    ...(spec.titleTranslations ? { titleTranslations: textMap(spec.titleTranslations) } : {}),
  };
  const draft = (await designer.get(`/api/v1/form-definitions/${formDefinitionId}`))["draft"] as Json | null;
  const saved = await designer.put(`/api/v1/form-definitions/${formDefinitionId}/draft`, { expectedDraftRevision: draft ? Number(draft["draftRevision"]) : 0, layoutJson: JSON.stringify(layout) });
  await designer.post(`/api/v1/form-definitions/${formDefinitionId}/publish`, { expectedDraftRevision: Number(saved["draftRevision"]), expectedCurrentVersionNumber: 0, changeReason: `C14 multilingual e2e ${run}` });
  if (spec.nameTranslations) {
    const names = await designer.get(`/api/v1/form-definitions/${formDefinitionId}/name-translations`);
    await designer.put(
      `/api/v1/form-definitions/${formDefinitionId}/name-translations`,
      { nameSourceLanguage: spec.sourceLanguage, translations: Object.entries(spec.nameTranslations).map(([languageCode, formDefinitionName]) => ({ languageCode, formDefinitionName, formDefinitionDescription: null, refreshSourceDigest: false })) },
      { "If-Match": `"${String(names["nameTranslationsRevision"])}"` },
    );
  }
  return { formDefinitionId, fieldIds, optionIds, relationshipIds };
}

/** A record of `formDefinitionId` (values by field key), waited until its accepted content revision exists. */
export async function createRecord(api: Api, formDefinitionId: string, values: Record<string, unknown>): Promise<string> {
  let formRecordId = "";
  await expect(async () => {
    formRecordId = (await api.post(`/api/v1/form-definitions/${formDefinitionId}/records`, { values, ownerTeamId: null, groups: [] }))["formRecordId"] as string;
  }).toPass({ timeout: 60_000 });
  await expect(async () => {
    const projection = await api.get(`/api/v1/form-records/${formRecordId}/projection`);
    expect(Number((projection["record"] as Json)["contentRevision"])).toBeGreaterThan(0);
  }).toPass({ timeout: 60_000 });
  return formRecordId;
}

/** Waits until the record's form content region is rendered. */
export async function openRecord(page: Page, formRecordId: string, query = "", edit = false): Promise<Locator> {
  await page.goto(`/app/records/${formRecordId}${edit ? "/edit" : ""}${query}`);
  const region = formRegion(page);
  await expect(region).toBeVisible({ timeout: 60_000 });
  return region;
}

export const normalize = normalizeSpace;
