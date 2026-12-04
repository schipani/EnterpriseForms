// Testing Library matchers (the app's vitest-env.d.ts is outside this package's type scope).
import "@testing-library/jest-dom/vitest";
import { fireEvent, render, screen, within } from "@testing-library/react";
import { describe, expect, it, vi } from "vitest";
import { TextArea, TextInput } from "./Field";
import { FieldRow } from "./FieldRow";
import { Select } from "./Select";
import { ToggleButtonGroup } from "./ToggleButtonGroup";

/** Shared-control consistency (owner assignment 2026-12-04): ToggleButtonGroup, FieldRow and the Select/TextInput extensions. */
describe("ToggleButtonGroup", () => {
  const options = [
    { value: "phone", label: "Phone" },
    { value: "tablet", label: "Tablet" },
    { value: "desktop", label: "Desktop", disabled: true },
  ] as const;

  it("is a fieldset named by a field-label legend, with control-height pressed-state buttons", () => {
    const onValueChange = vi.fn();
    render(<ToggleButtonGroup legend="Preview width" helpText="Shows the form at this width." value="tablet" onValueChange={onValueChange} options={options} />);
    const group = screen.getByRole("group", { name: "Preview width" });
    expect(group.tagName).toBe("FIELDSET");
    expect(within(group).getByText("Preview width")).toHaveClass("text-label", "font-medium", "mb-1.5");
    const buttons = within(group).getAllByRole("button");
    expect(buttons).toHaveLength(3);
    for (const button of buttons) {
      expect(button).toHaveAttribute("type", "button");
      expect(button.className).toContain("min-h-control ");
      expect(button.className).not.toContain("min-h-control-compact");
    }
    expect(within(group).getByRole("button", { name: "Tablet" })).toHaveAttribute("aria-pressed", "true");
    expect(within(group).getByRole("button", { name: "Phone" })).toHaveAttribute("aria-pressed", "false");
    expect(within(group).getByRole("button", { name: "Desktop" })).toBeDisabled();
    expect(group).toHaveAccessibleDescription("Shows the form at this width.");
    fireEvent.click(within(group).getByRole("button", { name: "Phone" }));
    expect(onValueChange).toHaveBeenCalledWith("phone");
    // Choosing the pressed option again changes nothing.
    fireEvent.click(within(group).getByRole("button", { name: "Tablet" }));
    expect(onValueChange).toHaveBeenCalledTimes(1);
  });

  it("can keep its legend for assistive technology only, stretch its buttons and be disabled as a whole", () => {
    render(<ToggleButtonGroup legend="Designer panes" hideLegend stretch disabled value="phone" onValueChange={() => undefined} options={options.slice(0, 2)} />);
    const group = screen.getByRole("group", { name: "Designer panes" });
    expect(within(group).getByText("Designer panes")).toHaveClass("sr-only");
    for (const button of within(group).getAllByRole("button")) {
      expect(button).toHaveClass("flex-1");
      expect(button).toBeDisabled();
    }
  });
});

describe("FieldRow", () => {
  it("is a top-aligned grid: one column on a phone, the requested columns from sm", () => {
    render(
      <FieldRow columns={3} data-testid="row">
        <TextInput label="A" />
        <TextInput label="B" helpText="Help pushes nothing." />
      </FieldRow>,
    );
    const row = screen.getByTestId("row");
    expect(row).toHaveClass("grid", "grid-cols-1", "items-start", "gap-4", "sm:grid-cols-3");
    expect(row.className).not.toContain("items-end");
  });

  it("defaults to two columns and offers four columns from lg", () => {
    const { rerender } = render(<FieldRow data-testid="row">x</FieldRow>);
    expect(screen.getByTestId("row")).toHaveClass("sm:grid-cols-2");
    rerender(
      <FieldRow columns={4} data-testid="row">
        x
      </FieldRow>,
    );
    expect(screen.getByTestId("row")).toHaveClass("sm:grid-cols-2", "lg:grid-cols-4");
  });
});

describe("Shared control extensions", () => {
  it("Select takes an id and marks the closed control with the selected option's language and direction", () => {
    render(<Select id="language-picker" label="Source language" value="ar" onValueChange={() => undefined} options={[{ value: "en", label: "English", lang: "en", dir: "ltr" }, { value: "ar", label: "العربية", lang: "ar", dir: "rtl" }]} />);
    const trigger = screen.getByRole("combobox", { name: "Source language" });
    expect(trigger).toHaveAttribute("id", "language-picker");
    const marked = within(trigger).getByText("العربية").closest("[lang]");
    expect(marked).toHaveAttribute("lang", "ar");
    expect(marked).toHaveAttribute("dir", "rtl");
  });

  it("TextInput and TextArea keep a caller's aria-describedby first and add help and error after it", () => {
    render(
      <>
        <p id="source-text">As on the document</p>
        <TextInput label="Translation" aria-describedby="source-text" helpText="In French." error="Remove the invisible characters." />
        <TextArea label="Description" aria-describedby="source-text" />
      </>,
    );
    const input = screen.getByRole("textbox", { name: "Translation" });
    const ids = input.getAttribute("aria-describedby")!.split(" ");
    expect(ids[0]).toBe("source-text");
    expect(ids).toHaveLength(3);
    expect(input).toHaveAttribute("aria-invalid", "true");
    expect(screen.getByRole("textbox", { name: "Description" })).toHaveAttribute("aria-describedby", "source-text");
  });
});
