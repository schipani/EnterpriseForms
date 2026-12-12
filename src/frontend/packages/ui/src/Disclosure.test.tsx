import "@testing-library/jest-dom/vitest";
import { fireEvent, render, screen } from "@testing-library/react";
import { describe, expect, it, vi } from "vitest";
import { Disclosure, InfoPopover } from "./Disclosure";

describe("Disclosure", () => {
  it("is a native details with a decorative chevron and a hint shown only while closed", () => {
    const { container } = render(
      <Disclosure summary="Limits" detail="max 100" level={3}>
        <p>Inner</p>
      </Disclosure>,
    );
    const details = container.querySelector("details")!;
    expect(details).not.toHaveAttribute("open");
    expect(screen.getByRole("heading", { level: 3 })).toHaveTextContent("Limits");
    expect(screen.getByText("max 100")).toBeInTheDocument();
    expect(container.querySelector("summary svg")).toHaveAttribute("aria-hidden", "true");
    details.open = true;
    fireEvent(details, new Event("toggle"));
    expect(screen.queryByText("max 100")).toBeNull();
  });
  it("controlled: reports toggles and follows `open`", () => {
    const onToggle = vi.fn();
    const { container, rerender } = render(<Disclosure summary="A" open onToggle={onToggle}>x</Disclosure>);
    const details = container.querySelector("details")!;
    expect(details).toHaveAttribute("open");
    details.open = false;
    fireEvent(details, new Event("toggle"));
    expect(onToggle).toHaveBeenCalledWith(false);
    rerender(<Disclosure summary="A" open={false} onToggle={onToggle}>x</Disclosure>);
    expect(details.open).toBe(false);
  });
});

describe("InfoPopover", () => {
  it("opens on click and focus, is a disclosure tied by aria-controls, and Esc closes it", () => {
    render(<InfoPopover label="About retention">Kept for seven years.</InfoPopover>);
    const button = screen.getByRole("button", { name: "About retention" });
    expect(button).toHaveAttribute("aria-expanded", "false");
    expect(screen.getByText("Kept for seven years.")).not.toBeVisible();
    fireEvent.click(button);
    expect(button).toHaveAttribute("aria-expanded", "true");
    const tip = screen.getByText("Kept for seven years.");
    expect(tip).toBeVisible();
    expect(tip).not.toHaveAttribute("role");
    expect(button.getAttribute("aria-controls")).toBe(tip.id);
    fireEvent.keyDown(document, { key: "Escape" });
    expect(button).toHaveAttribute("aria-expanded", "false");
  });
  it("opens on hover and stays open while hovered, including over the panel", () => {
    render(<InfoPopover label="About x">Text</InfoPopover>);
    const button = screen.getByRole("button", { name: "About x" });
    fireEvent.mouseEnter(button.parentElement!);
    expect(screen.getByText("Text")).toBeVisible();
    fireEvent.mouseLeave(button.parentElement!);
    expect(screen.getByText("Text")).not.toBeVisible();
  });
  it("closes when focus leaves", () => {
    render(<><InfoPopover label="About y">Text</InfoPopover><button type="button">Other</button></>);
    const button = screen.getByRole("button", { name: "About y" });
    fireEvent.focus(button);
    expect(button).toHaveAttribute("aria-expanded", "true");
    fireEvent.blur(button, { relatedTarget: screen.getByRole("button", { name: "Other" }) });
    expect(button).toHaveAttribute("aria-expanded", "false");
  });
});
