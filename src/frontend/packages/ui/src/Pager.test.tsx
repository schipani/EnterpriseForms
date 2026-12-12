import "@testing-library/jest-dom/vitest";
import { fireEvent, render, screen } from "@testing-library/react";
import { describe, expect, it, vi } from "vitest";
import { Pager } from "./Collections";

const base = { pageStart: 26, itemCount: 25, pageSize: 25, hasPrevious: true, hasNext: true, onPrevious: () => undefined, onNext: () => undefined, label: "People pages" };

describe("Pager", () => {
  it("with a total keeps the established summary and page text", () => {
    render(<Pager {...base} totalCount={120} />);
    expect(screen.getByRole("navigation", { name: "People pages" })).toHaveTextContent("Showing 26–50 of 120 results · Page 2 of 5");
  });
  it("without a total reads open-ended and never invents one", () => {
    render(<Pager {...base} />);
    const nav = screen.getByRole("navigation", { name: "People pages" });
    expect(nav).toHaveTextContent("Showing 26–50 · Page 2");
    expect(nav).not.toHaveTextContent(/ of /);
  });
  it("Previous and Next are real buttons, disabled at the ends and when busy", () => {
    const onNext = vi.fn();
    const { rerender } = render(<Pager {...base} totalCount={120} hasPrevious={false} onNext={onNext} />);
    expect(screen.getByRole("button", { name: "Previous" })).toBeDisabled();
    fireEvent.click(screen.getByRole("button", { name: "Next" }));
    expect(onNext).toHaveBeenCalled();
    rerender(<Pager {...base} totalCount={120} busy />);
    expect(screen.getByRole("button", { name: "Next" })).toBeDisabled();
  });
  it("a caller summary still replaces the text", () => {
    render(<Pager {...base} totalCount={3} summary={(r) => `custom ${r.first}-${r.last}`} />);
    expect(screen.getByText("custom 26-50")).toBeInTheDocument();
  });
  it("shows a labelled rows-per-page select only when onPageSizeChange is given", () => {
    const { rerender } = render(<Pager {...base} totalCount={120} />);
    expect(screen.queryByText("Rows per page")).toBeNull();
    rerender(<Pager {...base} totalCount={120} onPageSizeChange={() => undefined} />);
    expect(screen.getByRole("combobox", { name: "Rows per page" })).toHaveTextContent("25");
    rerender(<Pager {...base} totalCount={120} onPageSizeChange={() => undefined} pageSizeLabel="Per page" />);
    expect(screen.getByRole("combobox", { name: "Per page" })).toBeInTheDocument();
  });
});
