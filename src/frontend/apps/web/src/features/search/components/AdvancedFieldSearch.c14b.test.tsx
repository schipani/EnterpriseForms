import type { FieldSearchCapabilitiesResponse } from "@enterpriseforms/api-client";
import { fireEvent, render, screen, within } from "@testing-library/react";
import { beforeAll, describe, expect, it, vi } from "vitest";
import { AdvancedFieldSearch } from "./AdvancedFieldSearch";

/**
 * OD-C14b-5 (WP-0 §3.6): a record search builder lists options the organization disabled in a separate "No longer available" group,
 * still selectable, so historical records can be found; available options keep their order.
 */

beforeAll(() => {
  Element.prototype.hasPointerCapture ??= () => false;
  Element.prototype.releasePointerCapture ??= () => undefined;
  Element.prototype.scrollIntoView ??= () => undefined;
});

const FIELD = "0199a2b3-c4d5-7e6f-8123-456789abcde1";
const option = (n: number, displayText: string, availabilityStatus?: string) => ({ fieldOptionId: `0199a2b3-c4d5-7e6f-8123-45678900000${n}`, displayText, ...(availabilityStatus ? { availabilityStatus } : {}) });

const capabilities = {
  formDefinitionId: "0199a2b3-c4d5-7e6f-8123-456789abcd00",
  fieldValueSearchAvailable: true,
  unavailableReasonCode: null,
  fields: [{ fieldDefinitionId: FIELD, displayLabel: "Province", valueType: "Option", operators: ["equals"], options: [option(1, "Ontario", "Available"), option(2, "Quebec", "DisabledByOrganization"), option(3, "Manitoba")], minimumTextLength: 0, maximumTextLength: 0, inCurrentVersion: true }],
  notSearchableFields: [],
} as unknown as FieldSearchCapabilitiesResponse;

describe("record search builder (OD-C14b-5)", () => {
  it("shows organization-disabled options in a separate, selectable 'No longer available' group", () => {
    render(<AdvancedFieldSearch formSelected capabilities={capabilities} defaultExpanded onSearch={vi.fn()} />);
    const group = screen.getByRole("group", { name: "Condition 1" });
    const [field] = within(group).getAllByRole("combobox");
    fireEvent.keyDown(field!, { key: "ArrowDown" });
    fireEvent.click(screen.getByRole("option", { name: "Province" }));
    const value = within(group).getAllByRole("combobox").at(-1)!;
    fireEvent.keyDown(value, { key: "ArrowDown" });
    const listbox = screen.getByRole("listbox");
    expect(within(listbox).getAllByRole("option").map((item) => item.textContent)).toEqual(["Ontario", "Manitoba", "Quebec"]);
    const groups = within(listbox).getAllByRole("group");
    expect(within(groups[groups.length - 1]!).getByText("No longer available")).toBeInTheDocument();
    fireEvent.click(screen.getByRole("option", { name: "Quebec" }));
    expect(value).toHaveTextContent("Quebec");
  });
});
