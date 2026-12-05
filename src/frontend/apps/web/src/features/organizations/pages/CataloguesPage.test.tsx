import { describe, expect, it } from "vitest";
import { canManageCatalogues } from "./CataloguesPage";

// The PG-044 workspace and the PG-045 dependency sections are tested beside their components
// (components/catalogues/workspace and components/catalogues/dependencies).
describe("PG-044 owner capability", () => {
  it("accepts the finer catalogue capabilities as navigation hints", () => {
    expect(canManageCatalogues((c) => c === "organization.catalog.manage")).toBe(true);
    expect(canManageCatalogues((c) => c === "security.administer")).toBe(false);
  });
});
