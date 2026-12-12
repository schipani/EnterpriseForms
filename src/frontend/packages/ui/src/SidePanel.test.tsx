import "@testing-library/jest-dom/vitest";
import { fireEvent, render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { useState } from "react";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { SidePanel } from "./SidePanel";

describe("SidePanel (UX modernization P0)", () => {
  beforeEach(() => window.localStorage.clear());

  it("is a non-modal dialog named by its title, with close, collapse and a resize separator", async () => {
    const onClose = vi.fn();
    render(
      <SidePanel open onClose={onClose} title="Field properties" description="Given name" collapsible resizable footer={<button type="button">Done</button>}>
        <p>Body</p>
      </SidePanel>,
    );
    const dialog = screen.getByRole("dialog", { name: "Field properties" });
    expect(dialog).not.toHaveAttribute("aria-modal", "true");
    expect(screen.getByText("Body")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Done" })).toBeInTheDocument();
    const handle = screen.getByRole("separator", { name: "Resize panel" });
    expect(handle).toHaveAttribute("aria-orientation", "vertical");
    expect(handle).toHaveAttribute("aria-valuemin", "320");
    expect(handle).toHaveAccessibleDescription(/arrow keys/);
    await userEvent.click(screen.getByRole("button", { name: "Close panel" }));
    expect(onClose).toHaveBeenCalledTimes(1);
  });

  it("resizes with the arrow keys within the bounds and remembers the width per storage key", () => {
    Object.defineProperty(window, "innerWidth", { configurable: true, value: 1440 });
    render(
      <SidePanel open onClose={() => undefined} title="Panel" resizable storageKey="u1.designer">
        <p>Body</p>
      </SidePanel>,
    );
    const handle = screen.getByRole("separator", { name: "Resize panel" });
    handle.focus();
    fireEvent.keyDown(handle, { key: "Home" });
    expect(handle).toHaveAttribute("aria-valuenow", "320");
    fireEvent.keyDown(handle, { key: "ArrowLeft" });
    expect(handle).toHaveAttribute("aria-valuenow", "336");
    fireEvent.keyDown(handle, { key: "End" });
    expect(handle).toHaveAttribute("aria-valuenow", "720");
    expect(JSON.parse(window.localStorage.getItem("ef.sidePanel.u1.designer") ?? "{}")).toEqual({ width: 720 });
    expect(screen.getByRole("dialog")).toHaveStyle({ width: "720px" });
  });

  it("collapses to a rail with an expand control and remembers it", async () => {
    render(
      <SidePanel open onClose={() => undefined} title="Panel" collapsible storageKey="u1.panel">
        <p>Body</p>
      </SidePanel>,
    );
    await userEvent.click(screen.getByRole("button", { name: "Collapse panel" }));
    expect(screen.queryByText("Body")).toBeNull();
    expect(screen.getByRole("dialog", { name: "Panel" })).toHaveAttribute("data-collapsed", "true");
    expect(JSON.parse(window.localStorage.getItem("ef.sidePanel.u1.panel") ?? "{}")).toEqual({ collapsed: true });
    await userEvent.click(screen.getByRole("button", { name: "Expand panel" }));
    expect(screen.getByText("Body")).toBeInTheDocument();
  });

  it("asks before discarding unsaved changes on Escape and only closes when confirmed", async () => {
    const onClose = vi.fn();
    render(
      <SidePanel open onClose={onClose} title="Panel" dirty>
        <p>Body</p>
      </SidePanel>,
    );
    await userEvent.keyboard("{Escape}");
    expect(onClose).not.toHaveBeenCalled();
    expect(screen.getByRole("dialog", { name: "Discard unsaved changes?" })).toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "Keep editing" }));
    expect(onClose).not.toHaveBeenCalled();
    await userEvent.click(screen.getByRole("button", { name: "Close panel" }));
    await userEvent.click(screen.getByRole("button", { name: "Discard changes" }));
    expect(onClose).toHaveBeenCalledTimes(1);
  });

  it("returns focus to the opener when closed", async () => {
    function Host() {
      const [open, setOpen] = useState(false);
      return (
        <>
          <button type="button" onClick={() => setOpen(true)}>
            Open
          </button>
          <SidePanel open={open} onClose={() => setOpen(false)} title="Panel">
            <p>Body</p>
          </SidePanel>
        </>
      );
    }
    render(<Host />);
    const opener = screen.getByRole("button", { name: "Open" });
    await userEvent.click(opener);
    await userEvent.click(screen.getByRole("button", { name: "Close panel" }));
    expect(opener).toHaveFocus();
  });
});
