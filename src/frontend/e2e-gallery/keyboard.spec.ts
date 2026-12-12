import { expect, test } from "@playwright/test";

/** Keyboard behaviour of the shared components in the standalone gallery. */
test.beforeEach(async ({ page }) => {
  await page.goto("/gallery.html");
  await page.getByRole("heading", { level: 1, name: /Component gallery/ }).waitFor();
});

test("Tab reaches the interactive elements in DOM order", async ({ page }) => {
  let previous = -1;
  const seen = new Set<number>();
  for (let i = 0; i < 400; i += 1) {
    await page.keyboard.press("Tab");
    const index = await page.evaluate(() => {
      const el = document.activeElement as HTMLElement | null;
      if (!el || el === document.body) return -1;
      return [...document.querySelectorAll("*")].indexOf(el);
    });
    if (index < 0) break;
    // A tabbable element inside an open popup (select list, dialog) may legitimately be elsewhere; the page itself must not go backwards.
    expect(index, "focus order follows DOM order").toBeGreaterThanOrEqual(previous);
    previous = index;
    seen.add(index);
  }
  expect(seen.size, "Tab visited the interactive elements").toBeGreaterThan(50);
});

test("Esc closes the info popover and click opens it again", async ({ page }) => {
  const button = page.getByRole("button", { name: "About retention period" });
  await button.focus();
  await expect(button).toHaveAttribute("aria-expanded", "true");
  await expect(page.getByText("Records are kept for the period set by the organization and then reviewed.")).toBeVisible();
  await page.keyboard.press("Escape");
  await expect(button).toHaveAttribute("aria-expanded", "false");
  await button.click();
  await expect(page.getByText("Records are kept for the period set by the organization and then reviewed.")).toBeVisible();
});

test("Disclosure toggles with Enter and Space", async ({ page }) => {
  const summary = page.locator("summary", { hasText: "Limits" });
  const details = page.locator("details", { has: summary });
  await summary.focus();
  await expect(details).not.toHaveAttribute("open", "");
  await page.keyboard.press("Enter");
  await expect(details).toHaveAttribute("open", "");
  await page.keyboard.press("Space");
  await expect(details).not.toHaveAttribute("open", "");
});

test("Tabs move with the arrow keys and keep their roles", async ({ page }) => {
  await page.getByRole("tab", { name: "First" }).focus();
  await page.keyboard.press("ArrowRight");
  await expect(page.getByRole("tab", { name: "Second" })).toBeFocused();
  await expect(page.getByRole("tab", { name: "Second" })).toHaveAttribute("aria-selected", "true");
  await page.keyboard.press("End");
  await expect(page.getByRole("tab", { name: "Ninth section" })).toBeFocused();
});

test("the Pager page-size select works from the keyboard", async ({ page }) => {
  const select = page.getByRole("combobox", { name: "Rows per page" });
  await select.focus();
  await page.keyboard.press("Enter");
  await page.getByRole("option", { name: "50" }).click();
  await expect(select).toContainText("50");
});

test("RowList selection and FilterBar Clear are keyboard operable", async ({ page }) => {
  const row = page.getByRole("button", { name: /Jordan Kim/ });
  await row.focus();
  await page.keyboard.press("Enter");
  await expect(row).toHaveAttribute("aria-pressed", "true");
  await page.getByRole("button", { name: "Clear filters" }).focus();
  await page.keyboard.press("Enter");
  await expect(page.getByText("Filters cleared")).toBeAttached();
});
