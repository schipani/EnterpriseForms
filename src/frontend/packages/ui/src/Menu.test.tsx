import "@testing-library/jest-dom/vitest";
import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, it } from "vitest";
import { OverflowMenu } from "./Menu";

describe("OverflowMenu groups and destructive slot (UX modernization P0)", () => {
  it("keeps the flat items menu unchanged", async () => {
    render(<OverflowMenu label="More" items={[{ key: "a", content: <button type="button">Archive</button> }]} />);
    await userEvent.click(screen.getByRole("button", { name: "More" }));
    expect(screen.getByRole("menuitem", { name: "Archive" })).toBeInTheDocument();
    expect(screen.queryByRole("separator")).toBeNull();
  });

  it("renders labelled groups separated by rules and the destructive item last in danger text", async () => {
    render(
      <OverflowMenu
        label="More"
        groups={[
          { key: "share", label: "Sharing", items: [{ key: "s1", content: <button type="button">Share</button> }] },
          { key: "export", label: "Export", items: [{ key: "e1", content: <button type="button">Export CSV</button> }] },
          { key: "empty", label: "Nothing", items: [] },
        ]}
        destructive={{ key: "delete", content: <button type="button">Delete record</button> }}
      />,
    );
    await userEvent.click(screen.getByRole("button", { name: "More" }));
    const items = screen.getAllByRole("menuitem").map((item) => item.textContent);
    expect(items).toEqual(["Share", "Export CSV", "Delete record"]);
    expect(screen.getAllByRole("separator")).toHaveLength(2);
    expect(screen.getByText("Sharing")).toBeInTheDocument();
    expect(screen.queryByText("Nothing")).toBeNull();
    const destructive = screen.getByRole("menuitem", { name: "Delete record" });
    expect(destructive.className).toContain("text-danger");
    expect(destructive).toHaveAttribute("aria-description", "Destructive action");
  });

  it("renders nothing when every slot is empty", () => {
    const { container } = render(<OverflowMenu label="More" groups={[{ key: "g", items: [] }]} />);
    expect(container).toBeEmptyDOMElement();
  });
});
