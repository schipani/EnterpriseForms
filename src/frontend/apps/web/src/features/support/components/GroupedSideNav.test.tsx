import { NavigationIcons } from "@enterpriseforms/ui";
import { render, screen, within } from "@testing-library/react";
import type { ReactNode } from "react";
import { beforeEach, describe, expect, it, vi } from "vitest";

let pathname = "/app/user/language";

vi.mock("@tanstack/react-router", () => ({
  Link: ({ children, to, ...rest }: { children: ReactNode; to: string; "aria-expanded"?: boolean; "aria-controls"?: string; activeProps?: Record<string, string> }) => {
    const { activeProps, ...attributes } = rest;
    const current = pathname === to ? activeProps : undefined;
    return (
      <a href={to} {...attributes} {...current}>
        {children}
      </a>
    );
  },
  useRouterState: ({ select }: { select: (state: { location: { pathname: string } }) => unknown }) => select({ location: { pathname } }),
}));

const { SideNavLayout } = await import("./GroupedSideNav");

const groups = [{ id: "experience", title: "Expérience et préférences", icon: NavigationIcons.palette, items: [{ to: "/app/user/language", label: "Langue", icon: NavigationIcons.languages }] }];

const expandable = [
  {
    id: "appearance",
    title: "Appearance",
    icon: NavigationIcons.palette,
    items: [
      { to: "/app/o/branding", label: "Branding", icon: NavigationIcons.paintbrush },
      {
        to: "/app/o/catalogs/countries",
        label: "Catalogues",
        icon: NavigationIcons.clipboardCheck,
        children: [
          { to: "/app/o/catalogs/countries", label: "Countries" },
          { to: "/app/o/catalogs/languages", label: "Languages" },
        ],
      },
    ],
  },
];

beforeEach(() => {
  pathname = "/app/user/language";
});

/** Phase C14: the translated label names the navigation; element ids come from the stable `navId`, never from translated text. */
describe("SideNavLayout", () => {
  it("names the navigation with the label and derives ids from navId", () => {
    render(
      <SideNavLayout label="Utilisateur" navId="user" groups={groups}>
        <p>content</p>
      </SideNavLayout>,
    );
    expect(screen.getByRole("navigation", { name: "Utilisateur" })).toBeInTheDocument();
    expect(document.getElementById("user-nav-experience")).toHaveTextContent("Expérience et préférences");
    expect(screen.getByRole("list", { name: "Expérience et préférences" })).toBeInTheDocument();
  });

  it("keeps the label-derived ids when no navId is given", () => {
    render(<SideNavLayout label="Organization" groups={groups} />);
    expect(document.getElementById("organization-nav-experience")).not.toBeNull();
  });

  it("renders items without children as before: no expansion state and no nested list", () => {
    render(<SideNavLayout label="Utilisateur" navId="user" groups={groups} />);
    expect(screen.getByRole("link", { name: "Langue" })).not.toHaveAttribute("aria-expanded");
    expect(screen.queryByTestId("side-nav-children")).not.toBeInTheDocument();
  });
});

describe("SideNavLayout expandable item (BL-UX-02)", () => {
  it("is collapsed while another page is current, and its own link says so", () => {
    pathname = "/app/o/branding";
    render(<SideNavLayout label="Organization" navId="o" groups={expandable} />);
    const parent = screen.getByRole("link", { name: "Catalogues" });
    expect(parent).toHaveAttribute("aria-expanded", "false");
    expect(parent).not.toHaveAttribute("aria-controls");
    expect(screen.queryByRole("link", { name: "Countries" })).not.toBeInTheDocument();
  });

  it("opens beneath the item while one of its children is current, and marks only that child as the current page", () => {
    pathname = "/app/o/catalogs/languages";
    render(<SideNavLayout label="Organization" navId="o" groups={expandable} />);
    const parent = screen.getByRole("link", { name: "Catalogues" });
    expect(parent).toHaveAttribute("aria-expanded", "true");
    const sub = screen.getByRole("list", { name: "Catalogues" });
    expect(parent.getAttribute("aria-controls")).toBe(sub.id);
    expect(within(sub).getAllByRole("link").map((a) => a.textContent)).toEqual(["Countries", "Languages"]);
    expect(within(sub).getByRole("link", { name: "Languages" })).toHaveAttribute("aria-current", "page");
    expect(within(sub).getByRole("link", { name: "Countries" })).not.toHaveAttribute("aria-current");
  });

  it("links the item itself to its default child and leaves sibling items unaffected", () => {
    pathname = "/app/o/catalogs/countries";
    render(<SideNavLayout label="Organization" navId="o" groups={expandable} />);
    expect(screen.getByRole("link", { name: "Catalogues" })).toHaveAttribute("href", "/app/o/catalogs/countries");
    expect(screen.getByRole("link", { name: "Branding" })).not.toHaveAttribute("aria-expanded");
  });

  it("does not treat a similarly named path as a child (segment boundary)", () => {
    pathname = "/app/o/catalogs/countries-archive";
    render(<SideNavLayout label="Organization" navId="o" groups={expandable} />);
    expect(screen.getByRole("link", { name: "Catalogues" })).toHaveAttribute("aria-expanded", "false");
  });
});
