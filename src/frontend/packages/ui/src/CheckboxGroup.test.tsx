import "@testing-library/jest-dom/vitest";
import { fireEvent, render, screen } from "@testing-library/react";
import { describe, expect, it, vi } from "vitest";
import { CheckboxGroup } from "./CheckboxGroup";

describe("CheckboxGroup", () => {
  const options = [
    { value: "en", label: "English", secondary: "English", checked: true, disabled: true, helpText: "Always available." },
    { value: "fr", label: "French", secondary: "français", checked: false },
    { value: "es", label: "Spanish", secondary: "español", checked: true },
  ];

  it("is a named group of the shared checkboxes with help and error tied to the group", () => {
    render(<CheckboxGroup legend="Languages" required helpText="Choose the languages." error="Choose at least one." options={options} onCheckedChange={() => undefined} />);
    const group = screen.getByRole("group", { name: /Languages/ });
    expect(group.getAttribute("aria-describedby")?.split(" ")).toHaveLength(2);
    expect(screen.getAllByRole("checkbox")).toHaveLength(3);
    expect(screen.getByRole("alert")).toHaveTextContent("Choose at least one.");
    expect(screen.getByRole("checkbox", { name: /English/ })).toBeDisabled();
    expect(screen.getByRole("checkbox", { name: /English/ })).toBeChecked();
    expect(screen.getByText("Always available.")).toBeInTheDocument();
  });

  it("reports the toggled value and the new state, and not for a disabled choice", () => {
    const onCheckedChange = vi.fn();
    render(<CheckboxGroup legend="Languages" options={options} onCheckedChange={onCheckedChange} />);
    fireEvent.click(screen.getByRole("checkbox", { name: /French/ }));
    expect(onCheckedChange).toHaveBeenCalledWith("fr", true);
    fireEvent.click(screen.getByRole("checkbox", { name: /Spanish/ }));
    expect(onCheckedChange).toHaveBeenCalledWith("es", false);
    onCheckedChange.mockClear();
    fireEvent.click(screen.getByRole("checkbox", { name: /English/ }));
    expect(onCheckedChange).not.toHaveBeenCalled();
  });
});
