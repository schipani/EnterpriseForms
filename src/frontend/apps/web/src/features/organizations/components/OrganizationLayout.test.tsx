import { render, screen, within } from "@testing-library/react";
import { beforeEach, describe, expect, it, vi } from "vitest";

let capabilities: string[] = [];

vi.mock("@enterpriseforms/app-runtime", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@enterpriseforms/app-runtime")>()),
  useSession: () => ({ hasCapability: (c: string) => capabilities.includes(c) }),
}));
let pathname = "/app/organization";
vi.mock("@tanstack/react-router", () => ({
  Link: ({ to, children, className, "aria-expanded": expanded, "aria-controls": controls }: { to: string; children: React.ReactNode; className?: string; "aria-expanded"?: boolean; "aria-controls"?: string }) => (
    <a href={to} className={className} aria-expanded={expanded} aria-controls={controls}>
      {children}
    </a>
  ),
  useRouterState: ({ select }: { select: (state: { location: { pathname: string } }) => unknown }) => select({ location: { pathname } }),
}));

const { OrganizationLayout } = await import("./OrganizationLayout");

const renderLayout = () =>
  render(
    <OrganizationLayout title="Overview">
      <p>content</p>
    </OrganizationLayout>,
  );

beforeEach(() => {
  capabilities = ["organization.manage"];
  pathname = "/app/organization";
});

describe("OrganizationLayout navigation", () => {
  it("renders three labelled groups, each a list of links in the specified order", () => {
    renderLayout();
    const nav = screen.getByRole("navigation", { name: "Organization" });
    const groups = within(nav).getAllByRole("heading", { level: 2 }).map((h) => h.textContent);
    expect(groups).toEqual(["Organization", "Appearance & Localization", "Security & Governance"]);
    const lists = within(nav).getAllByRole("list");
    expect(lists.map((l) => within(l).getAllByRole("link").map((a) => a.textContent))).toEqual([
      ["Overview", "People", "Teams"],
      ["Branding", "Regional Settings", "Language", "Text Size", "Catalogues and Availability", "Catalogue Dependencies"],
      ["Data Protection", "Security Administrators", "Passphrase recovery", "Retention and Legal Holds", "Offboarding"],
    ]);
    // Each list is named by its group heading, and the headings are text, not links.
    expect(lists.map((l) => l.getAttribute("aria-labelledby"))).toEqual(groups.map((_, i) => within(nav).getAllByRole("heading", { level: 2 })[i]!.id));
    expect(within(nav).queryByRole("link", { name: "Appearance & Localization" })).not.toBeInTheDocument();
  });

  it("gives the navigation a wide column (18rem) so the longest label fits on one line", () => {
    const { container } = renderLayout();
    const grid = container.querySelector("nav")!.parentElement!;
    expect(grid.className).toContain("lg:grid-cols-[18rem_minmax(0,1fr)]");
  });

  it("hides the icons from assistive technology and sizes group icons 18px and item icons 16px", () => {
    renderLayout();
    const nav = screen.getByRole("navigation", { name: "Organization" });
    const icons = [...nav.querySelectorAll("svg")];
    // 3 group icons, 14 item icons and the chevrons of the two expandable items (Catalogues and Availability, Catalogue Dependencies)
    expect(icons).toHaveLength(3 + 14 + 2);
    expect(icons.every((i) => i.getAttribute("aria-hidden") === "true" && i.getAttribute("stroke-width") === "2")).toBe(true);
    expect(icons.slice(0, 1)[0]!.getAttribute("width")).toBe("18");
    expect(nav.querySelectorAll("li svg")[0]!.getAttribute("width")).toBe("16");
    expect(icons.every((i) => i.closest("a, h2"))).toBe(true);
  });

  it("uses the exact Lucide icons for the groups and items", () => {
    renderLayout();
    const nav = screen.getByRole("navigation", { name: "Organization" });
    const classes = [...nav.querySelectorAll("svg")].map((s) => [...s.classList].find((c) => c.startsWith("lucide-") && c !== "lucide")?.replace(/^lucide-/, ""));
    expect(classes).toEqual([
      "building-complex", // Lucide 1.x registers the specified name "building-2" as an alias of this icon (same glyph)
      "layout-dashboard", "users", "users-round",
      "palette", "paintbrush", "globe", "languages", "accessibility", "clipboard-check", "chevron-right", "globe", "chevron-right",
      "shield-check", "lock-keyhole", "shield-user", "lock-keyhole", "clipboard-check", "lock-keyhole",
    ]);
  });

  it("omits a group with no visible item instead of rendering an empty heading", () => {
    capabilities = ["security.administer"];
    renderLayout();
    const nav = screen.getByRole("navigation", { name: "Organization" });
    expect(within(nav).getAllByRole("heading", { level: 2 }).map((h) => h.textContent)).toEqual(["Organization", "Security & Governance"]);
    expect(within(nav).getByRole("link", { name: "Search Approvals" })).toBeInTheDocument();
    expect(within(nav).queryByRole("link", { name: "Branding" })).not.toBeInTheDocument();
  });

  it("shows no navigation and no group headings without any administration capability", () => {
    capabilities = [];
    renderLayout();
    expect(screen.queryByRole("navigation", { name: "Organization" })).not.toBeInTheDocument();
    expect(screen.getByText("No permission")).toBeInTheDocument();
  });
});

describe("OrganizationLayout catalogue sections (BL-UX-02)", () => {
  it("lists the catalogue sections beneath Catalogues and Availability only while one of them is open", () => {
    pathname = "/app/organization/catalogs/languages";
    renderLayout();
    const nav = screen.getByRole("navigation", { name: "Organization" });
    const parent = within(nav).getByRole("link", { name: "Catalogues and Availability" });
    expect(parent).toHaveAttribute("aria-expanded", "true");
    const children = within(nav).getByRole("list", { name: "Catalogues and Availability" });
    expect(within(children).getAllByRole("link").slice(0, 4).map((a) => a.textContent)).toEqual(["Countries", "Languages", "Provinces and Territories", "Time Zones"]);
    expect(within(children).getByRole("link", { name: "Languages" })).toHaveAttribute("href", "/app/organization/catalogs/languages");
  });

  it("leaves every other item as it was: only the two catalogue items are expandable, and only the open one is expanded", () => {
    pathname = "/app/organization/catalogs/countries";
    renderLayout();
    const nav = screen.getByRole("navigation", { name: "Organization" });
    const expandable = [...nav.querySelectorAll("[aria-expanded]")];
    expect(expandable.map((e) => e.textContent)).toEqual(["Catalogues and Availability", "Catalogue Dependencies"]);
    expect(expandable.map((e) => e.getAttribute("aria-expanded"))).toEqual(["true", "false"]);
  });

  it("opens the Catalogues and Availability link at the default section", () => {
    renderLayout();
    expect(screen.getByRole("link", { name: "Catalogues and Availability" })).toHaveAttribute("href", "/app/organization/catalogs/countries");
  });
});

describe("OrganizationLayout catalogue dependency sections (BL-UX-02 follow-up)", () => {
  it("lists the dependency sections beneath Catalogue Dependencies only while one of them is open, and collapses Catalogues and Availability", () => {
    pathname = "/app/organization/catalogs/dependencies/subdivisions-by-country";
    renderLayout();
    const nav = screen.getByRole("navigation", { name: "Organization" });
    expect(within(nav).getByRole("link", { name: "Catalogue Dependencies" })).toHaveAttribute("aria-expanded", "true");
    expect(within(nav).getByRole("link", { name: "Catalogues and Availability" })).toHaveAttribute("aria-expanded", "false");
    const children = within(nav).getByRole("list", { name: "Catalogue Dependencies" });
    expect(within(children).getAllByRole("link").map((a) => a.textContent)).toEqual(["Countries by Region", "Provinces, Territories and States by Country", "Organization Dependent Lists"]);
    expect(within(children).getByRole("link", { name: "Organization Dependent Lists" })).toHaveAttribute("href", "/app/organization/catalogs/dependencies/dependent-lists");
  });

  it("opens the Catalogue Dependencies link at its first section and is collapsed elsewhere", () => {
    pathname = "/app/organization/branding";
    renderLayout();
    const link = screen.getByRole("link", { name: "Catalogue Dependencies" });
    expect(link).toHaveAttribute("href", "/app/organization/catalogs/dependencies/countries-by-region");
    expect(link).toHaveAttribute("aria-expanded", "false");
  });
});
