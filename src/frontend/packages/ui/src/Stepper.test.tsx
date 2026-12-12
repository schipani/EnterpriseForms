import "@testing-library/jest-dom/vitest";
import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, it, vi } from "vitest";
import { Stepper } from "./Stepper";

const steps = [
  { key: "source", label: "Source" },
  { key: "mapping", label: "Mapping", description: "Match columns to fields" },
  { key: "review", label: "Review" },
];

describe("Stepper (UX modernization P0)", () => {
  it("is a named navigation with an ordered list, the current step marked and completed steps named as such", () => {
    render(<Stepper steps={steps} current={1} />);
    const nav = screen.getByRole("navigation", { name: "Progress" });
    const items = nav.querySelectorAll("ol > li");
    expect(items).toHaveLength(3);
    expect(items[1]).toHaveAttribute("aria-current", "step");
    expect(items[0]).not.toHaveAttribute("aria-current");
    expect(items[0]?.textContent).toContain("completed");
    expect(items[0]?.textContent).toContain("Step 1 of 3");
    expect(items[1]?.textContent).toContain("current step");
    expect(items[2]?.textContent).not.toContain("completed");
    expect(screen.queryByRole("button")).toBeNull();
  });

  it("makes only completed steps buttons when a step handler is given", async () => {
    const onStepSelect = vi.fn();
    render(<Stepper steps={steps} current={2} label="Import steps" onStepSelect={onStepSelect} />);
    expect(screen.getByRole("navigation", { name: "Import steps" })).toBeInTheDocument();
    expect(screen.getAllByRole("button")).toHaveLength(2);
    await userEvent.click(screen.getByRole("button", { name: /Mapping/ }));
    expect(onStepSelect).toHaveBeenCalledWith(1);
  });
});
