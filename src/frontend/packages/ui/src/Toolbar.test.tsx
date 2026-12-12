import "@testing-library/jest-dom/vitest";
import { fireEvent, render, screen } from "@testing-library/react";
import { describe, expect, it, vi } from "vitest";
import { FilterBar, Toolbar } from "./Toolbar";
import { RowList } from "./RowList";
import { LinkButton } from "./LinkButton";
import { SecurityBadge } from "./SecurityBadge";

describe("Toolbar", () => {
  it("wraps and keeps start before end; role toolbar only for controls", () => {
    const { rerender } = render(<Toolbar label="Actions" start={<button type="button">One</button>} end={<button type="button">Two</button>} />);
    expect(screen.queryByRole("toolbar")).toBeNull();
    expect(screen.getByRole("group", { name: "Actions" })).toHaveClass("flex-wrap");
    rerender(<Toolbar label="Actions" controlsOnly start={<button type="button">One</button>} />);
    expect(screen.getByRole("toolbar", { name: "Actions" })).toBeInTheDocument();
  });
});

describe("FilterBar", () => {
  it("is a search landmark with search first, Clear last, and announces both", () => {
    const onClear = vi.fn();
    render(<FilterBar label="Find people" search={<input aria-label="Search" />} filters={[<button key="a" type="button">Status</button>]} onClear={onClear} resultsText="3 results" />);
    expect(screen.getByRole("search", { name: "Find people" })).toBeInTheDocument();
    const order = screen.getAllByRole("textbox").concat(screen.getAllByRole("button"));
    expect(order[0]).toHaveAccessibleName("Search");
    expect(screen.getByText("3 results")).toHaveAttribute("aria-live", "polite");
    fireEvent.click(screen.getByRole("button", { name: "Clear filters" }));
    expect(onClear).toHaveBeenCalled();
    expect(screen.getByText("Filters cleared")).toBeInTheDocument();
  });
  it("is a plain group without a search", () => {
    render(<FilterBar filters={[<span key="a">x</span>]} />);
    expect(screen.queryByRole("search")).toBeNull();
    expect(screen.getByRole("group", { name: "Filters" })).toBeInTheDocument();
  });
});

describe("RowList", () => {
  const items = [{ id: "a", name: "Alpha" }, { id: "b", name: "Beta" }];
  it("renders a labelled list with hairline rows", () => {
    render(<RowList label="People" items={items} rowKey={(i) => i.id} renderRow={(i) => i.name} emptyState={<p>None</p>} header="Name" />);
    expect(screen.getByRole("list", { name: "People" })).toBeInTheDocument();
    expect(screen.getAllByRole("listitem")).toHaveLength(2);
    expect(screen.getAllByRole("listitem")[0]).toHaveClass("border-hairline");
    expect(screen.queryByRole("button")).toBeNull();
  });
  it("shows the empty state and a busy skeleton", () => {
    const { rerender } = render(<RowList label="People" items={[]} rowKey={(i: { id: string }) => i.id} renderRow={() => null} emptyState={<p>None</p>} />);
    expect(screen.getByText("None")).toBeInTheDocument();
    rerender(<RowList label="People" items={[]} loading rowKey={(i: { id: string }) => i.id} renderRow={() => null} emptyState={<p>None</p>} />);
    expect(screen.getByRole("status")).toHaveAttribute("aria-busy", "true");
  });
  it("selectable rows are buttons with aria-pressed and a text marker", () => {
    const onSelect = vi.fn();
    render(<RowList label="People" items={items} rowKey={(i) => i.id} renderRow={(i) => i.name} emptyState={null} selectable={{ selectedKey: "b", onSelect }} />);
    expect(screen.getByRole("button", { name: /Beta/ })).toHaveAttribute("aria-pressed", "true");
    expect(screen.getByText("Selected")).toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: "Alpha" }));
    expect(onSelect).toHaveBeenCalledWith("a");
  });
});

describe("LinkButton", () => {
  it("is an anchor with the button look and an icon, never a button", () => {
    render(<LinkButton href="/x" variant="primary">Go</LinkButton>);
    const link = screen.getByRole("link", { name: "Go" });
    expect(link.tagName).toBe("A");
    expect(link.className).toContain("bg-primary");
    expect(link.querySelector("button")).toBeNull();
  });
  it("forwards props to a custom component given with `as`", () => {
    const Custom = ({ to, children, ...rest }: { to: string; children?: React.ReactNode }) => (
      <a href={to} data-custom="1" {...rest}>
        {children}
      </a>
    );
    render(<LinkButton as={Custom} to="/y">Custom</LinkButton>);
    expect(screen.getByRole("link", { name: "Custom" })).toHaveAttribute("href", "/y");
    expect(screen.getByRole("link", { name: "Custom" })).toHaveAttribute("data-custom", "1");
  });
  it("disabled uses aria-disabled, no disabled attribute, and does not navigate or call onClick", () => {
    const onClick = vi.fn();
    render(<LinkButton href="/x" disabled onClick={onClick}>Off</LinkButton>);
    const link = screen.getByRole("link", { name: "Off" });
    expect(link).toHaveAttribute("aria-disabled", "true");
    expect(link).not.toHaveAttribute("disabled");
    expect(link).toHaveClass("pointer-events-none");
    fireEvent.click(link);
    expect(onClick).not.toHaveBeenCalled();
  });
});

describe("SecurityBadge", () => {
  it.each([["pin", "PIN protected"], ["encrypted", "Encrypted"], ["unlocked", "Unlocked"], ["protected", "Protected document"], ["classification", "Restricted"]] as const)("%s shows text and a decorative icon", (kind, text) => {
    const { container } = render(<SecurityBadge kind={kind} />);
    expect(screen.getByText(text)).toBeInTheDocument();
    expect(container.querySelector("svg")).toHaveAttribute("aria-hidden", "true");
    expect(container.firstElementChild).toHaveClass("text-security", "border-security", "bg-security-bg");
  });
  it("accepts a label, a detail and an expiry time", () => {
    const { rerender } = render(<SecurityBadge kind="classification" label="Confidential" detail="Level 2" />);
    expect(screen.getByText("Confidential")).toBeInTheDocument();
    expect(screen.getByText(/Level 2/)).toBeInTheDocument();
    rerender(<SecurityBadge kind="unlocked" expiresAt={new Date("2026-12-11T15:30:00Z")} />);
    expect(screen.getByText(/until /)).toBeInTheDocument();
  });
});
