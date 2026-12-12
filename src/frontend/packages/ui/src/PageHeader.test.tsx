import "@testing-library/jest-dom/vitest";
import { render, screen } from "@testing-library/react";
import { describe, expect, it } from "vitest";
import { Button } from "./Button";
import { PageHeader } from "./PageHeader";

describe("PageHeader (UX modernization P0)", () => {
  it("renders exactly one h1 with the title and keeps the legacy actions slot working", () => {
    render(<PageHeader title="My records" lead="Records you own or that are shared with you." actions={<Button>New record</Button>} />);
    expect(screen.getAllByRole("heading", { level: 1 })).toHaveLength(1);
    expect(screen.getByRole("heading", { level: 1 })).toHaveTextContent("My records");
    expect(screen.getByRole("group", { name: "Page actions" })).toContainElement(screen.getByRole("button", { name: "New record" }));
  });

  it("renders the eyebrow, the decorative icon and the structured action hierarchy with a More actions menu", () => {
    render(
      <PageHeader
        title="Jordan Kim"
        eyebrow="Accused"
        icon={<svg data-testid="icon" />}
        primary={<Button>Edit</Button>}
        secondary={<Button variant="secondary">Share</Button>}
        utilities={<Button variant="ghost">Refresh</Button>}
        overflow={[{ key: "export", content: <button type="button">Export</button> }]}
      />,
    );
    expect(screen.getByText("Accused")).toBeInTheDocument();
    expect(screen.getByTestId("icon").parentElement).toHaveAttribute("aria-hidden", "true");
    const group = screen.getByRole("group", { name: "Page actions" });
    const names = Array.from(group.querySelectorAll("button")).map((b) => b.getAttribute("aria-label") ?? b.textContent);
    // Utilities, secondary, primary, then the menu: the primary is the right-most labelled action.
    expect(names).toEqual(["Refresh", "Share", "Edit", "More actions"]);
  });

  it("renders a breadcrumb as a named navigation landmark and no eyebrow", () => {
    render(<PageHeader title="Countries" breadcrumb={<a href="/catalogues">Catalogues</a>} eyebrow="ignored" />);
    expect(screen.getByRole("navigation", { name: "Breadcrumb" })).toContainElement(screen.getByRole("link", { name: "Catalogues" }));
    expect(screen.queryByText("ignored")).toBeNull();
  });

  it("renders no action group when there is nothing to act on", () => {
    render(<PageHeader title="Help Centre" />);
    expect(screen.queryByRole("group")).toBeNull();
  });
});
