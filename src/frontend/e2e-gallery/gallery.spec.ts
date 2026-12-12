import AxeBuilder from "@axe-core/playwright";
import { expect, test, type Page } from "@playwright/test";
import { mkdirSync } from "node:fs";

/**
 * Component gallery matrix (UX modernization P0): the standalone gallery (`/gallery.html`, no API) under {light, dark} x {en, fr} x
 * {default, branded} plus forced-colours and reduced-motion cells, at the project's width (320 / 768 / 1440). Each cell runs axe
 * (WCAG 2.2 AA tags; zero serious/critical and zero wcag-tagged violations), checks there is no horizontal overflow, and saves a
 * full-page screenshot as evidence (not a pixel assertion). Keyboard behaviour is in keyboard.spec.ts.
 */
const OUTPUT = "../../artifacts/ux-p0/gallery";
mkdirSync(OUTPUT, { recursive: true });

async function openGallery(page: Page, theme: "light" | "dark", language: "en" | "fr", branded: boolean) {
  await page.goto("/gallery.html");
  await page.getByRole("heading", { level: 1, name: /Component gallery/ }).waitFor();
  await page.getByRole("button", { name: theme === "dark" ? "Dark" : "Light", exact: true }).click();
  await page.getByRole("button", { name: language === "fr" ? "Français" : "English", exact: true }).click();
  if (branded) await page.getByRole("button", { name: "Sample branding", exact: true }).click();
  await page.waitForTimeout(150);
}

async function scan(page: Page, label: string) {
  const results = await new AxeBuilder({ page }).withTags(["wcag2a", "wcag2aa", "wcag21a", "wcag21aa", "wcag22aa", "best-practice"]).disableRules(["region"]).analyze();
  const violations = results.violations.filter((v) => v.impact === "serious" || v.impact === "critical" || v.tags.some((t) => t.startsWith("wcag")));
  expect(violations.map((v) => `${label}: ${v.id} (${v.impact}) ${v.nodes.map((n) => n.target.join(" ")).slice(0, 3).join("; ")}`)).toEqual([]);
  const overflow = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
  expect(overflow, `${label}: horizontal overflow`).toBeLessThanOrEqual(0);
}

for (const theme of ["light", "dark"] as const) {
  for (const language of ["en", "fr"] as const) {
    for (const branded of [false, true]) {
      const brand = branded ? "branded" : "default";
      test(`matrix ${theme} ${language} ${brand}`, async ({ page }, info) => {
        const width = info.project.use.viewport?.width;
        await openGallery(page, theme, language, branded);
        await page.screenshot({ path: `${OUTPUT}/${width}-${theme}-${language}-${brand}.png`, fullPage: true });
        await scan(page, `${width}-${theme}-${language}-${brand}`);
      });
    }
  }
}

test("matrix forced colours", async ({ page }, info) => {
  const width = info.project.use.viewport?.width;
  await page.emulateMedia({ forcedColors: "active" });
  await openGallery(page, "light", "en", false);
  await page.screenshot({ path: `${OUTPUT}/${width}-forced-colors.png`, fullPage: true });
  await scan(page, `${width}-forced-colors`);
});

test("matrix reduced motion", async ({ page }, info) => {
  const width = info.project.use.viewport?.width;
  await page.emulateMedia({ reducedMotion: "reduce" });
  await openGallery(page, "light", "en", false);
  await page.screenshot({ path: `${OUTPUT}/${width}-reduced-motion.png`, fullPage: true });
  await scan(page, `${width}-reduced-motion`);
  const animated = await page.evaluate(() => [...document.querySelectorAll("*")].filter((el) => getComputedStyle(el).animationName !== "none" && parseFloat(getComputedStyle(el).animationDuration) > 0.01).length);
  expect(animated, "no running animation under reduced motion").toBe(0);
});
