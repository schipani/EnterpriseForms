import type { FieldDefinitionResponse } from "@enterpriseforms/api-client";
import { choicesFor } from "@enterpriseforms/form-renderer";
import { describe, expect, it } from "vitest";
import { toRendererFields } from "./recordModel";

/**
 * Phase C14b (§4G, AC-C14b-05/08): the projection's per-option `availabilityStatus` (any dropdown, list-bound or not — including the
 * FIELD_OPTION overlay) filters NEW choices in editors; a stored selection stays visible and marked. No status = nothing known.
 */

const field = {
  fieldDefinitionId: "0199a2b3-c4d5-7e6f-8123-456789abf001",
  fieldKey: "status",
  fieldDisplayName: "Status",
  fieldDataType: "Option",
  fieldClassification: "Internal",
  lifecycleStatus: "Available",
  fieldDefinitionRevision: 1,
  fieldProtectionMode: "Standard",
  protectionPolicyRevision: 1,
  optionSelectionMode: "Single",
  options: [
    { fieldOptionId: "0199a2b3-c4d5-7e6f-8123-456789abf011", optionKey: "open", optionDisplayText: "Open", optionSortOrder: 1, isActive: true, availabilityStatus: "Available" },
    { fieldOptionId: "0199a2b3-c4d5-7e6f-8123-456789abf012", optionKey: "held", optionDisplayText: "Held", optionSortOrder: 2, isActive: true, availabilityStatus: "DisabledByOrganization", unavailableCause: "DISABLED_BY_ORGANIZATION" },
    { fieldOptionId: "0199a2b3-c4d5-7e6f-8123-456789abf013", optionKey: "closed", optionDisplayText: "Closed", optionSortOrder: 3, isActive: true },
  ],
} as unknown as FieldDefinitionResponse;

describe("projection option availability in editors", () => {
  it("marks an organization-disabled option not selectable, keeps it for a stored value, and leaves an unknown status alone", () => {
    const [renderer] = toRendererFields([field]);
    expect(renderer!.options.map((option) => [option.optionKey, option.isActive, option.organizationDisabled === true])).toEqual([
      ["open", true, false],
      ["held", false, true],
      ["closed", true, false],
    ]);
    expect(choicesFor(undefined, renderer!).map((choice) => choice.optionKey)).toEqual(["open", "closed"]);
    const stored = choicesFor(undefined, renderer!, ["held"]);
    expect(stored.find((choice) => choice.optionKey === "held")).toMatchObject({ isActive: false, unavailableReason: "DisabledByOrganization" });
  });
});
