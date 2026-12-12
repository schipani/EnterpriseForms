import "@testing-library/jest-dom/vitest";
import { render, screen, within } from "@testing-library/react";
import { describe, expect, it } from "vitest";
import { KpiStrip, kpiStripLayout } from "./KpiStrip";

const items = (count: number, extra: Partial<{ loading: boolean; failed: boolean }> = {}) => Array.from({ length: count }, (_, i) => ({ key: `k${i}`, label: `Metric ${i + 1}`, value: String(i), ...extra }));

describe("KpiStrip", () => {
  it("is a labelled region with one cell per metric, the value in body ink and the detail under it", () => {
    render(<KpiStrip label="Summary" items={[{ key: "a", label: "Accessible records", value: "4", detail: "Top-level records" }, { key: "b", label: "Draft", value: "3" }]} />);
    const strip = screen.getByRole("region", { name: "Summary" });
    expect(within(strip).getByText("Accessible records").closest("div")).toHaveTextContent("4Top-level records");
    expect(within(strip).getByText("Draft").closest("div")).toHaveTextContent("3");
    expect(strip).not.toHaveAttribute("aria-busy");
    expect(screen.queryByRole("status")).not.toBeInTheDocument();
  });

  it("has exactly one polite status while any cell loads and never shows a missing number as zero", () => {
    const { rerender } = render(<KpiStrip label="Summary" items={[{ key: "a", label: "Draft", value: "0", loading: true }, { key: "b", label: "Submitted", value: "1" }]} />);
    expect(screen.getByRole("region", { name: "Summary" })).toHaveAttribute("aria-busy", "true");
    expect(screen.getAllByRole("status")).toHaveLength(1);
    expect(screen.getByRole("status")).toHaveTextContent("Loading summary");
    expect(screen.queryByText("0")).not.toBeInTheDocument();
    expect(screen.getByText("Submitted").closest("div")).toHaveTextContent("1");
    rerender(<KpiStrip label="Summary" loadingLabel="Loading numbers" items={[{ key: "a", label: "Draft", value: "0", failed: true }, { key: "b", label: "Submitted", value: "1", loading: true }]} />);
    expect(screen.getByRole("status")).toHaveTextContent("Loading numbers");
    expect(screen.getByText("Draft").closest("div")).toHaveTextContent("Unavailable");
    expect(screen.queryByText("0")).not.toBeInTheDocument();
  });

  it("groups caller actions under the strip's name and shows the caller's error and empty nodes without fetching", () => {
    const { rerender } = render(<KpiStrip label="Summary" items={items(2)} describedBy="scope" actions={<button type="button">Refresh summary</button>} error={<p>Some numbers are unavailable.</p>} />);
    expect(within(screen.getByRole("group", { name: "Actions for Summary" })).getByRole("button", { name: "Refresh summary" })).toBeInTheDocument();
    expect(screen.getByRole("region", { name: "Summary" })).toHaveAttribute("aria-describedby", "scope");
    expect(screen.getByText("Some numbers are unavailable.")).toBeInTheDocument();
    rerender(<KpiStrip label="Summary" items={[]} empty={<p>No metrics.</p>} />);
    expect(screen.getByText("No metrics.")).toBeInTheDocument();
    expect(screen.queryByText("Metric 1")).not.toBeInTheDocument();
  });

  it("lays out seven metrics as 2 + 2 + 2 + 1 full-width on a phone, 4 + 3 shared on a tablet and one row on a desktop", () => {
    const layout = kpiStripLayout(7);
    expect(layout.grid).toBe("grid-cols-12 xl:grid-cols-7");
    expect(layout.cells.slice(0, 6).every((c) => c.startsWith("col-span-6 "))).toBe(true);
    expect(layout.cells[6]).toBe("col-span-12 md:col-span-4 xl:col-span-1");
    expect(layout.cells.slice(0, 4).every((c) => c.includes(" md:col-span-3 "))).toBe(true);
    expect(layout.cells.slice(4).every((c) => c.includes(" md:col-span-4 "))).toBe(true);
  });

  it("fills every row for other counts (four, five, six) and keeps a full-width single cell when a row would hold one", () => {
    expect(kpiStripLayout(4).cells.map((c) => c.split(" ")[1])).toEqual(["md:col-span-3", "md:col-span-3", "md:col-span-3", "md:col-span-3"]);
    expect(kpiStripLayout(5).cells.map((c) => c.split(" ")[1])).toEqual(["md:col-span-3", "md:col-span-3", "md:col-span-3", "md:col-span-3", "md:col-span-12"]);
    expect(kpiStripLayout(6).cells.map((c) => c.split(" ")[1])).toEqual(["md:col-span-3", "md:col-span-3", "md:col-span-3", "md:col-span-3", "md:col-span-6", "md:col-span-6"]);
    expect(kpiStripLayout(5).cells.map((c) => c.split(" ")[0])).toEqual(["col-span-6", "col-span-6", "col-span-6", "col-span-6", "col-span-12"]);
    expect(kpiStripLayout(6).grid).toBe("grid-cols-12 xl:grid-cols-6");
    expect(kpiStripLayout(8).grid).toBe("grid-cols-12 xl:grid-cols-12");
    expect(kpiStripLayout(8).cells.map((c) => c.split(" ")[2])).toEqual(["xl:col-span-2", "xl:col-span-2", "xl:col-span-2", "xl:col-span-2", "xl:col-span-2", "xl:col-span-2", "xl:col-span-6", "xl:col-span-6"]);
  });
});
