import "@testing-library/jest-dom/vitest";
import { fireEvent, render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, it, vi } from "vitest";
import { readFileSync } from "node:fs";
import { resolve } from "node:path";

// Vitest runs from the frontend workspace root.
const frontend = (path: string) => readFileSync(resolve(process.cwd(), path), "utf8");
import { Button } from "./Button";
import { KpiStrip } from "./KpiStrip";
import { LinkButton } from "./LinkButton";

describe("Button busy state (UX P1 round 3)", () => {
  it("stays focusable: aria-disabled and aria-busy, no native disabled, no live region", () => {
    render(<Button busy>Save</Button>);
    const button = screen.getByRole("button", { name: /Save/ });
    button.focus();
    expect(button).toHaveFocus();
    expect(button).toHaveAttribute("aria-busy", "true");
    expect(button).toHaveAttribute("aria-disabled", "true");
    expect(button).not.toBeDisabled();
    expect(button.querySelector("[aria-live]")).toBeNull();
    expect(button).toHaveAccessibleName("Save");
  });
  it("blocks activation and submission while busy, and passes clicks through when not busy", () => {
    const onClick = vi.fn();
    const onSubmit = vi.fn((event: React.FormEvent) => event.preventDefault());
    const { rerender } = render(
      <form onSubmit={onSubmit}>
        <Button type="submit" busy onClick={onClick}>Save</Button>
      </form>,
    );
    fireEvent.click(screen.getByRole("button", { name: /Save/ }));
    expect(onClick).not.toHaveBeenCalled();
    expect(onSubmit).not.toHaveBeenCalled();
    rerender(
      <form onSubmit={onSubmit}>
        <Button type="submit" onClick={onClick}>Save</Button>
      </form>,
    );
    const idle = screen.getByRole("button", { name: "Save" });
    expect(idle).not.toHaveAttribute("aria-disabled");
    expect(idle).not.toHaveAttribute("aria-busy");
    expect(idle.querySelector("[aria-live]")).toBeNull();
    fireEvent.click(idle);
    expect(onClick).toHaveBeenCalledTimes(1);
    expect(onSubmit).toHaveBeenCalledTimes(1);
  });
  it("keyboard Enter/Space on the focused busy submit button and implicit submission from a text input neither submit nor call onClick", async () => {
    const user = userEvent.setup();
    const onClick = vi.fn();
    const onSubmit = vi.fn((event: React.FormEvent) => event.preventDefault());
    render(
      <form onSubmit={onSubmit}>
        <input aria-label="Title" />
        <Button type="submit" busy onClick={onClick}>Save</Button>
      </form>,
    );
    const button = screen.getByRole("button", { name: "Save" });
    expect(button).toHaveAccessibleName("Save");
    button.focus();
    await user.keyboard("{Enter}");
    await user.keyboard(" ");
    expect(button).toHaveFocus();
    await user.click(screen.getByLabelText("Title"));
    await user.keyboard("abc{Enter}");
    expect(onClick).not.toHaveBeenCalled();
    expect(onSubmit).not.toHaveBeenCalled();
    expect(button).toHaveAccessibleName("Save");
  });
  it("a genuinely disabled button keeps the native attribute", () => {
    render(<Button disabled>Off</Button>);
    expect(screen.getByRole("button", { name: "Off" })).toBeDisabled();
  });
});

describe("LinkButton typed router props (UX P1 round 3)", () => {
  it("takes `params` and `search` typed by the component given through `as`", () => {
    const RouteLink = ({ to, params, search, children, ...rest }: { to: "/forms/$formId"; params: { formId: string }; search?: { tab?: "a" | "b" }; children?: React.ReactNode }) => (
      <a href={to.replace("$formId", params.formId) + (search?.tab ? `?tab=${search.tab}` : "")} {...rest}>
        {children}
      </a>
    );
    render(
      <LinkButton as={RouteLink} to="/forms/$formId" params={{ formId: "7" }} search={{ tab: "b" }}>
        Open
      </LinkButton>,
    );
    expect(screen.getByRole("link", { name: "Open" })).toHaveAttribute("href", "/forms/7?tab=b");
    // @ts-expect-error params must match the target component's own type
    void (<LinkButton as={RouteLink} to="/forms/$formId" params={{ wrong: 1 }}>x</LinkButton>);
    // @ts-expect-error `to` is not accepted on a plain anchor
    void (<LinkButton to="/x">x</LinkButton>);
  });
});

describe("KPI display type role (UX P1 round 3)", () => {
  it("KpiStrip values use the documented text-kpi role, not a raw size", () => {
    render(<KpiStrip label="Summary" items={[{ key: "a", label: "Open", value: "12" }]} />);
    const value = screen.getByText("12");
    expect(value).toHaveClass("text-kpi");
    expect(value.className).not.toContain("text-2xl");
  });
  it("the role is defined once as a token and wired in each app stylesheet", () => {
    const tokens = frontend("packages/design-tokens/src/tokens.css");
    expect(tokens).toMatch(/--ui-text-kpi:\s*1\.5rem/);
    for (const app of ["web", "platform-console"]) {
      const css = frontend(`apps/${app}/src/app/styles.css`);
      expect(css).toMatch(/--text-kpi:\s*var\(--ui-text-kpi\)/);
    }
  });
});
