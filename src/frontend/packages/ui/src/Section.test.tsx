import "@testing-library/jest-dom/vitest";
import { render, screen, within } from "@testing-library/react";
import { describe, expect, it } from "vitest";
import { Section } from "./Section";
import { Skeleton } from "./Skeleton";
import { KeyValueList } from "./KeyValueList";
import { Card, DescriptionList } from "./Surfaces";

describe("Section", () => {
  it("is a region named by its heading, with a summary and actions grouped under the title", () => {
    render(
      <Section title="Contacts" summary="Who to call." actions={<button type="button">Add</button>}>
        <p>Body</p>
      </Section>,
    );
    const region = screen.getByRole("region", { name: "Contacts" });
    expect(within(region).getByRole("heading", { level: 2, name: "Contacts" })).toHaveClass("text-section", "font-semibold");
    expect(within(region).getByText("Who to call.")).toHaveClass("text-help");
    expect(within(region).getByRole("group", { name: "Actions for Contacts" })).toContainElement(screen.getByRole("button", { name: "Add" }));
    expect(region).toHaveClass("border-t", "border-hairline");
  });
  it("level 3 renders h3 and rule=false drops the hairline", () => {
    render(<Section title="Sub" level={3} rule={false} />);
    expect(screen.getByRole("heading", { level: 3 })).toBeInTheDocument();
    expect(screen.getByRole("region", { name: "Sub" })).not.toHaveClass("border-t");
  });
});

describe("Skeleton", () => {
  it("is a busy status with accessible text and the requested bar count", () => {
    const { container } = render(<Skeleton lines={4} label="Loading people" />);
    const status = screen.getByRole("status");
    expect(status).toHaveAttribute("aria-busy", "true");
    expect(status).toHaveTextContent("Loading people");
    expect(container.querySelectorAll("[aria-hidden='true']")).toHaveLength(4);
    expect(container.querySelector("span.motion-safe\\:animate-pulse")).not.toBeNull();
  });
  it("defaults the text to the catalogue", () => {
    render(<Skeleton />);
    expect(screen.getByRole("status")).toHaveTextContent("Loading");
  });
});

describe("KeyValueList and DescriptionList", () => {
  it("renders a dl with terms and details; columns apply from 640px", () => {
    const { container } = render(<KeyValueList columns={2} items={[{ term: "Name", detail: "Ada" }, { term: "Role", detail: "Clerk", key: "r" }]} />);
    expect(container.querySelector("dl")).toHaveClass("grid-cols-1", "sm:grid-cols-2");
    expect(screen.getByText("Name")).toHaveClass("text-label", "text-muted");
    expect(screen.getByText("Ada")).toHaveClass("text-body-copy");
  });
  it("DescriptionList keeps its term and detail structure and layout", () => {
    const { container } = render(<DescriptionList items={[{ term: "Status", detail: "Open" }]} />);
    expect(container.querySelector("dl")).toHaveClass("sm:grid-cols-[max-content_1fr]");
    expect(container.querySelector("dt")).toHaveTextContent("Status");
    expect(container.querySelector("dd")).toHaveTextContent("Open");
  });
});

describe("Card variants", () => {
  it("defaults to plain with the established look", () => {
    const { container } = render(<Card title="T">x</Card>);
    const card = container.firstElementChild as HTMLElement;
    expect(card).toHaveAttribute("data-card-variant", "plain");
    expect(card.className).toContain("rounded-panel border border-line bg-surface p-5");
    expect(card.className).not.toContain("hover:");
  });
  it("interactive adds hover and focus-within; form is marked", () => {
    render(
      <>
        <Card variant="interactive" as="div">
          a
        </Card>
        <Card variant="form" as="div">
          b
        </Card>
      </>,
    );
    expect(screen.getByText("a")).toHaveClass("hover:bg-hover", "focus-within:ring-focus");
    expect(screen.getByText("b")).toHaveAttribute("data-card-variant", "form");
  });
});
