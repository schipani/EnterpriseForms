import { NavigationIcons } from "@enterpriseforms/ui";
import { render, screen } from "@testing-library/react";
import type { ReactNode } from "react";
import { describe, expect, it, vi } from "vitest";

vi.mock("@tanstack/react-router", () => ({
  Link: ({ children, to }: { children: ReactNode; to: string }) => <a href={to}>{children}</a>,
}));

const { SideNavLayout } = await import("./GroupedSideNav");

const groups = [{ id: "experience", title: "Expérience et préférences", icon: NavigationIcons.palette, items: [{ to: "/app/user/language", label: "Langue", icon: NavigationIcons.languages }] }];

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
});
