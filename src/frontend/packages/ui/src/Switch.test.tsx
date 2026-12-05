// Testing Library matchers (the app's vitest-env.d.ts is outside this package's type scope).
import "@testing-library/jest-dom/vitest";
import { fireEvent, render, screen } from "@testing-library/react";
import { useState } from "react";
import { describe, expect, it, vi } from "vitest";
import { Switch } from "./Switch";

/** BL-UX-02: the on/off setting added for Catalogues and Availability (a new shared control; nothing else uses it yet). */
describe("Switch", () => {
  it("is a switch named by its label, with the state in aria-checked and in visible words", () => {
    render(<Switch label="Availability of Canada" checked onCheckedChange={() => undefined} onText="Enabled" offText="Disabled" />);
    const control = screen.getByRole("switch", { name: "Availability of Canada" });
    expect(control).toHaveAttribute("aria-checked", "true");
    expect(control.tagName).toBe("BUTTON");
    expect(control).toHaveAttribute("type", "button");
    expect(screen.getByText("Enabled")).toBeInTheDocument();
    expect(screen.queryByText("Disabled")).not.toBeInTheDocument();
  });

  it("shows the off text when off and reports the requested value on activation", () => {
    const onCheckedChange = vi.fn();
    render(<Switch label="Availability of Canada" checked={false} onCheckedChange={onCheckedChange} onText="Enabled" offText="Disabled" />);
    expect(screen.getByRole("switch")).toHaveAttribute("aria-checked", "false");
    expect(screen.getByText("Disabled")).toBeInTheDocument();
    fireEvent.click(screen.getByRole("switch"));
    expect(onCheckedChange).toHaveBeenCalledWith(true);
  });

  it("toggles back and forth when the caller keeps the state", () => {
    function Harness() {
      const [on, setOn] = useState(true);
      return <Switch label="Option" checked={on} onCheckedChange={setOn} onText="On" offText="Off" />;
    }
    render(<Harness />);
    fireEvent.click(screen.getByRole("switch"));
    expect(screen.getByText("Off")).toBeInTheDocument();
    fireEvent.click(screen.getByRole("switch"));
    expect(screen.getByText("On")).toBeInTheDocument();
  });

  it("does not change when disabled, and can be described by an explanation", () => {
    const onCheckedChange = vi.fn();
    render(
      <>
        <p id="why">English always stays available.</p>
        <Switch label="English" checked disabled describedBy="why" onCheckedChange={onCheckedChange} onText="Enabled" />
      </>,
    );
    const control = screen.getByRole("switch", { name: "English" });
    expect(control).toBeDisabled();
    expect(control).toHaveAccessibleDescription("English always stays available.");
    fireEvent.click(control);
    expect(onCheckedChange).not.toHaveBeenCalled();
  });

  it("uses the control height and logical (right-to-left safe) spacing", () => {
    const { container } = render(<Switch label="Option" checked={false} onCheckedChange={() => undefined} />);
    expect(container.firstElementChild).toHaveClass("min-h-control");
    const knob = container.querySelector("[aria-hidden=true]") as HTMLElement;
    expect(knob.className).toContain("start-0.5");
    expect(knob.className).not.toMatch(/(^|\s)(left|right|ml|mr)-/);
  });
});
