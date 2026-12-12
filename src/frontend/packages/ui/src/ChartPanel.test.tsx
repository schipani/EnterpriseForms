import "@testing-library/jest-dom/vitest";
import { render, screen, within } from "@testing-library/react";
import { describe, expect, it } from "vitest";
import { ChartPanel } from "./ChartPanel";

describe("ChartPanel", () => {
  it("renders a level-2 heading, a summary, grouped actions and the children; it is not a landmark by default", () => {
    render(
      <ChartPanel title="Records by status" summary="Top-level records." actions={<button type="button">Refresh Records by status chart</button>}>
        <p>chart</p>
      </ChartPanel>,
    );
    expect(screen.getByRole("heading", { level: 2, name: "Records by status" })).toHaveClass("text-section", "font-semibold");
    expect(screen.getByText("Top-level records.")).toHaveClass("text-help");
    expect(within(screen.getByRole("group", { name: "Actions for Records by status" })).getByRole("button")).toBeInTheDocument();
    expect(screen.getByText("chart")).toBeInTheDocument();
    expect(screen.queryByRole("region")).not.toBeInTheDocument();
  });

  it("can be a region named by its heading, at level 3", () => {
    render(<ChartPanel title="Upload activity" level={3} region />);
    expect(within(screen.getByRole("region", { name: "Upload activity" })).getByRole("heading", { level: 3 })).toBeInTheDocument();
  });

  it("shows a labelled skeleton while loading, the caller's error above already-shown data, and marks a refresh busy", () => {
    const { rerender } = render(
      <ChartPanel title="Record activity" loading loadingLabel="Loading record activity">
        <p>chart</p>
      </ChartPanel>,
    );
    expect(screen.getByRole("status")).toHaveTextContent("Loading record activity");
    expect(screen.queryByText("chart")).not.toBeInTheDocument();
    rerender(
      <ChartPanel title="Record activity" error={<p>The request failed.</p>} busy>
        <p>chart</p>
      </ChartPanel>,
    );
    expect(screen.queryByRole("status")).not.toBeInTheDocument();
    expect(screen.getByText("The request failed.")).toBeInTheDocument();
    expect(screen.getByText("chart").parentElement).toHaveAttribute("aria-busy", "true");
  });
});
