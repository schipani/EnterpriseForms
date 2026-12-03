import "@testing-library/jest-dom/vitest";
import { resetLanguageSource, setLanguageSource } from "@enterpriseforms/i18n";
import { fireEvent, render, screen, within } from "@testing-library/react";
import axe from "axe-core";
import { afterEach, beforeAll, describe, expect, it, vi } from "vitest";
import { CatalogOptionPicker, UnavailableValue, type CatalogPickerOption } from "./CatalogOptionPicker";

/** Phase C14b WP-0 §3.5/§3.11, AC-C14b-05/12: the shared catalogue picker renders the server order verbatim. */

beforeAll(() => {
  Element.prototype.hasPointerCapture ??= () => false;
  Element.prototype.releasePointerCapture ??= () => undefined;
  Element.prototype.scrollIntoView ??= () => undefined;
});
afterEach(() => resetLanguageSource());

const french = () => setLanguageSource({ getLanguage: () => "fr", subscribe: () => () => undefined });

async function axeViolations(container: HTMLElement): Promise<string[]> {
  const result = await axe.run(container, { rules: { "color-contrast": { enabled: false } } });
  return result.violations.map((violation) => violation.id);
}

// Deliberately NOT alphabetical: Toronto, Winnipeg, Vancouver (Canadian tier), then New_York, Chicago (other tier).
const zones: CatalogPickerOption[] = [
  { value: "America/Toronto", label: "Eastern Time (America/Toronto)", contextReason: "ORGANIZATION_COUNTRY", isDefault: true },
  { value: "America/Winnipeg", label: "Central Time (America/Winnipeg)", contextReason: "ORGANIZATION_COUNTRY" },
  { value: "America/Vancouver", label: "Pacific Time (America/Vancouver)", contextReason: "ORGANIZATION_COUNTRY" },
  { value: "America/New_York", label: "Eastern Time (America/New_York)", contextReason: "OTHER" },
  { value: "America/Chicago", label: "Central Time (America/Chicago)", contextReason: "OTHER" },
];

const open = () => fireEvent.keyDown(screen.getByRole("combobox"), { key: "ArrowDown" });

describe("CatalogOptionPicker", () => {
  it("renders the server order verbatim, groups consecutive tiers and marks the default without moving it", () => {
    render(<CatalogOptionPicker label="Time zone" value="America/Toronto" onValueChange={() => undefined} options={zones} />);
    open();
    const listbox = screen.getByRole("listbox");
    const names = within(listbox).getAllByRole("option").map((option) => option.textContent ?? "");
    expect(names.map((name) => name.replace("Organization default", "").trim())).toEqual(zones.map((zone) => zone.label));
    expect(within(listbox).getByText("Related to your organization's country")).toBeInTheDocument();
    expect(within(listbox).getByText("Other")).toBeInTheDocument();
    expect(within(listbox).getAllByRole("group")).toHaveLength(2);
    // The default stays first only because the server put it first; it carries a marker.
    expect(within(listbox).getAllByRole("option")[0]).toHaveTextContent("Organization default");
  });

  it("does not group a list whose options share one tier (lists without affinity keep database order)", () => {
    const plain = zones.map((zone) => ({ ...zone, contextReason: "OTHER" }));
    render(<CatalogOptionPicker label="Zone" value={undefined} onValueChange={() => undefined} options={plain} />);
    open();
    expect(within(screen.getByRole("listbox")).queryAllByRole("group")).toHaveLength(0);
  });

  it("shows exactly the enabled choices it receives (Ontario organization: two zones, AC-C14b-03)", () => {
    const onValueChange = vi.fn();
    render(<CatalogOptionPicker label="Time zone" value="America/Toronto" onValueChange={onValueChange} options={zones.slice(0, 2)} />);
    open();
    expect(screen.getAllByRole("option")).toHaveLength(2);
    fireEvent.click(screen.getByRole("option", { name: /Winnipeg/ }));
    expect(onValueChange).toHaveBeenCalledWith("America/Winnipeg");
  });

  it("offers the OD-C14b-5 'No longer available' group as a separate, selectable group (record search)", () => {
    const onValueChange = vi.fn();
    render(<CatalogOptionPicker label="Province" value={undefined} onValueChange={onValueChange} options={[{ value: "on", label: "Ontario" }]} unavailableOptions={[{ value: "qc", label: "Quebec" }]} />);
    open();
    const groups = within(screen.getByRole("listbox")).getAllByRole("group");
    expect(within(groups[groups.length - 1]!).getByText("No longer available")).toBeInTheDocument();
    fireEvent.click(screen.getByRole("option", { name: "Quebec" }));
    expect(onValueChange).toHaveBeenCalledWith("qc");
  });

  it("shows a stored disabled value as the selected, non-selectable item with the instruction (AC-C14b-05)", () => {
    render(<CatalogOptionPicker label="Time zone" value="Europe/Rome" onValueChange={() => undefined} options={zones} historical={{ label: "Europe/Rome", status: "DisabledByOrganization" }} />);
    expect(screen.getByRole("combobox")).toHaveTextContent("Europe/Rome (Disabled by organization)");
    expect(screen.getByText(/Your organization has disabled this choice/)).toBeInTheDocument();
    open();
    expect(screen.getByRole("option", { name: /Europe\/Rome/ })).toHaveAttribute("aria-disabled", "true");
  });

  it("pages with the server cursor and filters loaded choices without reordering them", () => {
    const onLoadMore = vi.fn();
    render(<CatalogOptionPicker label="Time zone" value="America/Toronto" onValueChange={() => undefined} options={zones} hasMore onLoadMore={onLoadMore} filterLabel="Filter" />);
    fireEvent.click(screen.getByRole("button", { name: "Show more choices" }));
    expect(onLoadMore).toHaveBeenCalledTimes(1);
    fireEvent.change(screen.getByRole("textbox", { name: "Filter" }), { target: { value: "central" } });
    open();
    const names = screen.getAllByRole("option").map((option) => option.textContent ?? "");
    // The selected Toronto is kept; Winnipeg before Chicago exactly as received.
    expect(names.map((name) => name.replace("Organization default", "").trim())).toEqual(["Eastern Time (America/Toronto)", "Central Time (America/Winnipeg)", "Central Time (America/Chicago)"]);
  });

  it("is in Canadian French when the interface is French", () => {
    french();
    render(
      <>
        <CatalogOptionPicker label="Fuseau" value="Europe/Rome" onValueChange={() => undefined} options={zones} historical={{ label: "Europe/Rome", status: "DisabledByOrganization" }} hasMore onLoadMore={() => undefined} />
        <UnavailableValue label="Québec" status="DeactivatedByDesigner" instruction />
      </>,
    );
    expect(screen.getByRole("combobox")).toHaveTextContent("Europe/Rome (Désactivée par l'organisation)");
    expect(screen.getByRole("button", { name: "Afficher plus d'options" })).toBeInTheDocument();
    expect(screen.getByText("N'est plus disponible")).toBeInTheDocument();
    expect(screen.getByText(/Cette option n'est plus disponible/)).toBeInTheDocument();
  });

  it("has no axe violations, closed and with a historical value", async () => {
    const { container } = render(
      <main>
        <CatalogOptionPicker label="Time zone" value="Europe/Rome" onValueChange={() => undefined} options={zones} historical={{ label: "Europe/Rome", status: "DisabledByOrganization" }} hasMore onLoadMore={() => undefined} filterLabel="Filter" />
        <UnavailableValue label="Quebec" status="DisabledByOrganization" instruction />
      </main>,
    );
    expect(await axeViolations(container)).toEqual([]);
  });
});
