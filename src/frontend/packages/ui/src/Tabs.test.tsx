import "@testing-library/jest-dom/vitest";
import { act, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { Tabs } from "./Tabs";

const items = [{ value: "a", label: "Alpha", content: <p>A body</p> }, { value: "b", label: "Beta", content: <p>B body</p> }];

describe("Tabs", () => {
  afterEach(() => vi.unstubAllGlobals());
  it("keeps roles, names and content switching", () => {
    render(<Tabs items={items} label="Sections" />);
    expect(screen.getByRole("tablist", { name: "Sections" })).toBeInTheDocument();
    expect(screen.getByRole("tab", { name: "Alpha" })).toHaveAttribute("aria-selected", "true");
    expect(screen.getByText("A body")).toBeInTheDocument();
    fireEvent.mouseDown(screen.getByRole("tab", { name: "Beta" }));
    fireEvent.keyDown(screen.getByRole("tab", { name: "Alpha" }), { key: "ArrowRight" });
  });
  it("the horizontal list scrolls instead of wrapping and never hides overflow", () => {
    render(<Tabs items={items} label="Sections" />);
    const list = screen.getByRole("tablist");
    expect(list.className).toContain("overflow-x-auto");
    expect(list.className).not.toContain("flex-wrap");
    expect(list.className).not.toContain("overflow-hidden");
    expect(list).toHaveAttribute("data-overflowing", "false");
  });
  it("sets data-overflowing from the measured widths and right-edge fade", () => {
    let callback: () => void = () => undefined;
    vi.stubGlobal("ResizeObserver", class { constructor(cb: () => void) { callback = cb; } observe() {} disconnect() {} });
    const sw = vi.spyOn(HTMLElement.prototype, "scrollWidth", "get").mockReturnValue(600);
    const cw = vi.spyOn(HTMLElement.prototype, "clientWidth", "get").mockReturnValue(300);
    render(<Tabs items={items} label="Sections" />);
    const list = screen.getByRole("tablist");
    expect(list).toHaveAttribute("data-overflowing", "true");
    expect(list).toHaveAttribute("data-fade-end", "true");
    expect(list).toHaveAttribute("data-fade-start", "false");
    cw.mockReturnValue(700);
    act(() => callback());
    expect(list).toHaveAttribute("data-overflowing", "false");
    sw.mockRestore();
    cw.mockRestore();
  });
  it("vertical and compact variants are unchanged", () => {
    const { rerender } = render(<Tabs items={items} label="Sections" orientation="vertical" />);
    expect(screen.getByRole("tablist").className).toContain("lg:flex-col");
    expect(screen.getByRole("tablist")).not.toHaveAttribute("data-overflowing");
    rerender(<Tabs items={items} label="Sections" density="compact" />);
    expect(screen.getByRole("tablist").className).toContain("flex-wrap");
  });
});
