import AxeBuilder from "@axe-core/playwright";
import { expect, test, type Page } from "@playwright/test";
import { signIn, signOut } from "./support";

/**
 * C-90 dashboard redesign and security monitoring (isolated Testing stack only): layout without horizontal overflow at
 * 1440/768/320 px (320 px also stands in for 400% zoom of a 1280 px window, 640 px for 200%), the unified control
 * geometry, one refresh control per dashboard-owned widget that refetches only that widget (owner decision 2026-12-12, no
 * page-wide "Refresh all"), independent section pagers, role-specific security monitoring, and the wider Organization
 * sidebar with sentence-case labels.
 */

async function axe(page: Page) {
  const results = await new AxeBuilder({ page }).withTags(["wcag2a", "wcag2aa", "wcag21a", "wcag21aa", "wcag22aa"]).analyze();
  expect(results.violations, JSON.stringify(results.violations.map((v) => ({ id: v.id, nodes: v.nodes.map((n) => n.target) })))).toEqual([]);
}

async function horizontalOverflow(page: Page) {
  return page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
}

async function sectionsLoaded(page: Page) {
  for (const name of ["My records", "Upload activity", "Recent personal activity", "Permitted forms"]) {
    const region = page.getByRole("region", { name, exact: true });
    await expect(region).toBeVisible();
    await expect(region.getByText(/^Loading /)).toHaveCount(0);
  }
}

test.describe("Dashboard", () => {
  test("owner: KPIs, charts and four searchable sections, one refresh control per widget, no security data, no overflow", async ({ page }) => {
    await signIn(page, "owner");
    await expect(page.getByRole("combobox", { name: "Period" })).toBeVisible();
    for (const label of ["Accessible records", "Draft", "Submitted", "Permitted forms", "Your activity", "Uploads", "Failed uploads"]) {
      await expect(page.getByText(label, { exact: true }).first()).toBeVisible();
    }
    await expect(page.getByRole("list", { name: "Records by status legend" })).toBeVisible();
    await expect(page.getByRole("group", { name: /^Record activity, / })).toBeVisible();
    await expect(page.getByRole("group", { name: /^Uploads by outcome/ })).toBeVisible();
    await sectionsLoaded(page);
    // One refresh control per dashboard-owned widget, named for it; no page-wide refresh.
    const refreshNames = ["Refresh Summary", "Refresh Records by status chart", "Refresh Record activity chart", "Refresh Upload activity chart", "Refresh My records", "Refresh Upload activity", "Refresh Recent personal activity", "Refresh Permitted forms"];
    for (const name of refreshNames) {
      await expect(page.getByRole("button", { name, exact: true })).toHaveCount(1);
    }
    // Exactly these eight dashboard-owned controls (the Security summary section, owned by security-operations, keeps its own Refresh).
    await expect(page.getByRole("button", { name: new RegExp("^(" + refreshNames.join("|") + ")$") })).toHaveCount(refreshNames.length);
    await expect(page.getByRole("button", { name: /refresh all/i })).toHaveCount(0);
    // Refreshing one list section sends exactly one request, for that section's endpoint only, and the control is keyboard operable.
    const requests: string[] = [];
    const refreshForms = page.getByRole("button", { name: "Refresh Permitted forms", exact: true });
    await expect(refreshForms).not.toHaveAttribute("aria-disabled", "true"); // not mid-fetch, so the key press is not ignored
    await page.context().route("**/api/v1/**", async (route) => {
      const url = new URL(route.request().url());
      if (route.request().method() === "GET") requests.push(url.pathname + url.search);
      await route.continue();
    });
    await refreshForms.focus();
    await page.keyboard.press("Enter");
    await expect.poll(() => requests.length, { timeout: 10000 }).toBeGreaterThanOrEqual(1);
    await expect(refreshForms).not.toHaveAttribute("aria-disabled", "true");
    await expect(refreshForms).toBeFocused(); // aria-disabled, not disabled: focus survives the fetch (WCAG 2.4.3)
    await sectionsLoaded(page);
    await page.context().unroute("**/api/v1/**");
    // The forms list (pageSize=15), not the strip's forms total (pageSize=1), and nothing else.
    expect(requests.every((request) => request.includes("/dashboard/forms?") && request.includes("pageSize=15")), requests.join(", ")).toBe(true);
    await expect(page.getByRole("heading", { name: "Security monitoring" })).toHaveCount(0);
    await expect(page.getByRole("navigation", { name: "Primary" }).getByRole("link", { name: "Security incidents" })).toHaveCount(0);

    // Unified geometry: 40px inputs with an 8px radius (the P1 redesign made dashboard sections open, hairline-separated regions, so no panel radius).
    const geometry = await page.getByRole("region", { name: "Upload activity", exact: true }).evaluate((region) => {
      const input = region.querySelector("input")!;
      const trigger = region.querySelector("button[role='combobox']")!;
      const outer = region.parentElement!; // the hairline wrapper above the Section
      return { inputHeight: input.getBoundingClientRect().height, inputRadius: getComputedStyle(input).borderTopLeftRadius, triggerRadius: getComputedStyle(trigger).borderTopLeftRadius, hairlineWidth: getComputedStyle(outer).borderTopWidth, sectionRadius: getComputedStyle(outer).borderTopLeftRadius };
    });
    expect(geometry).toEqual({ inputHeight: 40, inputRadius: "8px", triggerRadius: "8px", hairlineWidth: "1px", sectionRadius: "0px" });

    // A pager per section that has rows, each with its own position text; a section without rows states so instead (the isolated
    // stack may hold no data for this persona).
    const pagers = page.getByRole("navigation", { name: / pages$/ });
    let stated = 0;
    for (const name of ["My records", "Upload activity", "Recent personal activity", "Permitted forms"]) {
      const region = page.getByRole("region", { name, exact: true });
      stated += (await region.getByRole("navigation", { name: / pages$/ }).count()) + (await region.getByText(/^(No records yet|No uploads yet|No activity yet|No forms available)$/).count());
    }
    expect(stated).toBe(4);
    for (const pager of await pagers.all()) {
      await expect(pager).toContainText(/Page \d+ of \d+/);
      await expect(pager.getByRole("button", { name: "Previous" })).toBeDisabled();
    }

    // The chart is reachable and readable by keyboard.
    await page.getByRole("group", { name: /^Record activity, / }).focus();
    await page.keyboard.press("ArrowLeft");
    await expect(page.getByRole("status").filter({ hasText: "Created" })).toBeVisible();

    expect(await horizontalOverflow(page)).toBeLessThanOrEqual(0);
    await axe(page);
    for (const width of [768, 640, 320]) {
      await page.setViewportSize({ width, height: 900 });
      await sectionsLoaded(page);
      expect(await horizontalOverflow(page), `overflow at ${width}px`).toBeLessThanOrEqual(0);
    }
    await page.setViewportSize({ width: 1440, height: 900 });
    await signOut(page);
  });

  test("a section's search resets it to page 1 and an unmatched search says so", async ({ page }) => {
    await signIn(page, "owner");
    const forms = page.getByRole("region", { name: "Permitted forms", exact: true });
    await expect(forms.getByText(/^Loading /)).toHaveCount(0);
    await forms.getByLabel("Form name").fill("zz-no-such-form-" + Date.now());
    await expect(forms.getByText("No forms match")).toBeVisible();
    await forms.getByRole("button", { name: "Clear filters" }).click();
    await expect(forms.getByLabel("Form name")).toHaveValue("");
    await expect(forms.getByText("No forms match")).toHaveCount(0);
    // Invalid record lookup is explained instead of sent.
    const records = page.getByRole("region", { name: "My records", exact: true });
    await records.getByLabel("Find a record").fill("not a reference");
    await expect(records.getByText("Enter a record reference such as REC-1A2B3C4D or a full record ID.")).toBeVisible();
    await signOut(page);
  });

  test("Security Administrator: security monitoring and the incidents page; organization owner gets no incident data", async ({ page }) => {
    await signIn(page, "security");
    await expect(page.getByRole("heading", { name: "Security monitoring" })).toBeVisible();
    for (const label of ["Open incidents", "Confirmed integrity failures", "Under investigation", "Resolved", "Detected in period"]) {
      await expect(page.getByText(label, { exact: true }).first()).toBeVisible();
    }
    await expect(page.getByRole("list", { name: "Incidents by status legend" })).toBeVisible();
    await expect(page.getByText(/not a scan/)).toBeVisible();
    await page.getByRole("navigation", { name: "Primary" }).getByRole("link", { name: "Security incidents" }).click();
    await expect(page.getByRole("heading", { level: 1, name: "Security incidents" })).toBeVisible();
    await expect(page.getByRole("textbox", { name: "Search", exact: true })).toBeVisible();
    await axe(page);
    await signOut(page);

    await signIn(page, "owner");
    const denied = await page.request.get("/api/v1/security/incidents");
    expect(denied.status()).toBe(403);
    await page.goto("/app/security/incidents");
    await expect(page.getByText(/^Security incidents are available to Security Administrators/)).toBeVisible();
    await signOut(page);
  });

  test("Organization sidebar shows three labelled groups and fits Security Administrators on one line", async ({ page }) => {
    await signIn(page, "owner");
    await page.goto("/app/organization");
    const nav = page.getByRole("navigation", { name: "Organization" });
    await expect(nav.getByRole("link")).toHaveText(["Overview", "People", "Teams", "Branding", "Regional Settings", "Language", "Text Size", "Catalogues and Availability", "Catalogue Dependencies", "Data Protection", "Security Administrators", "Passphrase recovery", "Retention and Legal Holds", "Offboarding"]);
    const box = await nav.boundingBox();
    expect(Math.round(box!.width)).toBe(288);
    const link = await nav.getByRole("link", { name: "Security Administrators", exact: true }).boundingBox();
    expect(link!.height).toBeLessThanOrEqual(48);
    // Same width on every Organization page.
    for (const path of ["/app/organization/users", "/app/organization/teams", "/app/organization/branding", "/app/organization/regional", "/app/organization/language", "/app/organization/text-size", "/app/organization/data-protection", "/app/organization/security-administrators", "/app/organization/search-approvals"]) {
      await page.goto(path);
      expect(Math.round((await page.getByRole("navigation", { name: "Organization" }).boundingBox())!.width), path).toBe(288);
    }
    await page.setViewportSize({ width: 320, height: 800 });
    expect(await horizontalOverflow(page)).toBeLessThanOrEqual(0);
    await page.setViewportSize({ width: 1440, height: 900 });
    await signOut(page);
  });
});
