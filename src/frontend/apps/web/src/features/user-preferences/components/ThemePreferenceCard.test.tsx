import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, describe, expect, it } from "vitest";
import { ThemePreferenceCard } from "./ThemePreferenceCard";

afterEach(() => {
  window.localStorage.clear();
  delete document.documentElement.dataset.theme;
});

describe("ThemePreferenceCard", () => {
  it("applies and remembers Dark, then returns to the device setting", async () => {
    render(<ThemePreferenceCard />);
    await userEvent.click(screen.getByRole("radio", { name: "Dark" }));
    expect(document.documentElement.dataset.theme).toBe("dark");
    expect(window.localStorage.getItem("ef.theme")).toBe("dark");
    await userEvent.click(screen.getByRole("radio", { name: "Use my device setting" }));
    expect(window.localStorage.getItem("ef.theme")).toBeNull();
    expect(document.documentElement.dataset.theme).toBe("light");
  });
});
