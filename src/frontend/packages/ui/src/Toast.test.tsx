import "@testing-library/jest-dom/vitest";
import { act, render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { ToastProvider, useToast, type ToastOptions } from "./Toast";

function Trigger({ options }: { options: ToastOptions }) {
  const toast = useToast();
  return (
    <button type="button" onClick={() => toast.show(options)}>
      Show
    </button>
  );
}

describe("Toast (UX modernization P0)", () => {
  beforeEach(() => vi.useFakeTimers({ shouldAdvanceTime: true }));
  afterEach(() => vi.useRealTimers());

  it("always renders one polite status region named Notifications, empty until a toast is shown", () => {
    render(
      <ToastProvider>
        <Trigger options={{ text: "Saved." }} />
      </ToastProvider>,
    );
    const region = screen.getByRole("status", { name: "Notifications" });
    expect(region).toHaveAttribute("aria-live", "polite");
    expect(region).toBeEmptyDOMElement();
  });

  it("shows one toast at a time, queues the next, dismisses on the button and leaves after its duration", async () => {
    const user = userEvent.setup({ advanceTimers: vi.advanceTimersByTime });
    render(
      <ToastProvider>
        <Trigger options={{ text: "Saved.", link: <a href="/x">View</a>, duration: 1000 }} />
      </ToastProvider>,
    );
    await user.click(screen.getByRole("button", { name: "Show" }));
    await user.click(screen.getByRole("button", { name: "Show" }));
    expect(screen.getAllByText("Saved.")).toHaveLength(1);
    expect(screen.getByRole("link", { name: "View" })).toBeInTheDocument();
    await user.click(screen.getByRole("button", { name: "Dismiss notification" }));
    // The queued second toast replaces it.
    expect(screen.getAllByText("Saved.")).toHaveLength(1);
    act(() => vi.advanceTimersByTime(1100));
    expect(screen.queryByText("Saved.")).toBeNull();
  });

  it("pauses the timer while hovered", async () => {
    const user = userEvent.setup({ advanceTimers: vi.advanceTimersByTime });
    render(
      <ToastProvider>
        <Trigger options={{ text: "Copied.", duration: 1000 }} />
      </ToastProvider>,
    );
    await user.click(screen.getByRole("button", { name: "Show" }));
    await user.hover(screen.getByText("Copied."));
    act(() => vi.advanceTimersByTime(3000));
    expect(screen.getByText("Copied.")).toBeInTheDocument();
    await user.unhover(screen.getByText("Copied."));
    act(() => vi.advanceTimersByTime(1100));
    expect(screen.queryByText("Copied.")).toBeNull();
  });

  it("refuses to work without a provider", () => {
    vi.spyOn(console, "error").mockImplementation(() => undefined);
    expect(() => render(<Trigger options={{ text: "x" }} />)).toThrow(/ToastProvider/);
  });
  it("Escape dismisses the visible toast without moving focus and without preventing the key", async () => {
    const user = userEvent.setup({ advanceTimers: vi.advanceTimersByTime });
    render(
      <ToastProvider>
        <Trigger options={{ text: "Saved." }} />
      </ToastProvider>,
    );
    const show = screen.getByRole("button", { name: "Show" });
    await user.click(show);
    expect(screen.getByText("Saved.")).toBeInTheDocument();
    const event = new KeyboardEvent("keydown", { key: "Escape", bubbles: true, cancelable: true });
    act(() => {
      show.dispatchEvent(event);
    });
    expect(screen.queryByText("Saved.")).toBeNull();
    expect(show).toHaveFocus();
    expect(event.defaultPrevented).toBe(false);
  });

  it("Escape leaves the toast alone while another overlay is open or has already handled the key", async () => {
    const user = userEvent.setup({ advanceTimers: vi.advanceTimersByTime });
    render(
      <ToastProvider>
        <Trigger options={{ text: "Saved." }} />
      </ToastProvider>,
    );
    await user.click(screen.getByRole("button", { name: "Show" }));
    const handled = new KeyboardEvent("keydown", { key: "Escape", bubbles: true, cancelable: true });
    handled.preventDefault();
    act(() => {
      document.body.dispatchEvent(handled);
    });
    expect(screen.getByText("Saved.")).toBeInTheDocument();
    const dialog = document.createElement("div");
    dialog.setAttribute("role", "dialog");
    document.body.appendChild(dialog);
    await user.keyboard("{Escape}");
    expect(screen.getByText("Saved.")).toBeInTheDocument();
    dialog.remove();
    await user.keyboard("{Escape}");
    expect(screen.queryByText("Saved.")).toBeNull();
  });
});
