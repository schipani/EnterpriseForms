import { createMemoryHistory } from "@tanstack/react-router";
import { describe, expect, it } from "vitest";
import { createAppRouter } from "./router";

/** The addresses of the Catalogue Dependencies sections (PG-045), in navigation order. */
const DEPENDENCY_PATHS = ["countries-by-region", "subdivisions-by-country", "dependent-lists"] as const;

/** The addresses of the sections, in navigation order (stable identifiers: bookmarks and links rely on them). */
const SECTION_PATHS = ["countries", "languages", "provinces-territories", "time-zones", "regions", "date-formats", "number-formats", "lists", "form-options"] as const;

/**
 * Phase C14b: PG-044 and PG-045 are registered routes (the catalogued route segment `catalogs` is a stable identifier, C-229).
 * BL-UX-02: PG-044 is a workspace whose sections have their own addresses; the base address redirects to the default section.
 */
describe("organization catalogue routes", () => {
  it("redirects the PG-045 base address to its first section (bookmarks and links to the old page keep working)", async () => {
    const router = createAppRouter(createMemoryHistory({ initialEntries: ["/app/organization/catalogs/dependencies"] }));
    await router.load();
    expect(router.state.location.pathname).toBe("/app/organization/catalogs/dependencies/countries-by-region");
  });

  it.each(DEPENDENCY_PATHS)("PG-045 %s has its own direct address", async (segment) => {
    const path = `/app/organization/catalogs/dependencies/${segment}`;
    const router = createAppRouter(createMemoryHistory({ initialEntries: [path] }));
    await router.load();
    expect(router.state.location.pathname).toBe(path);
    expect(router.state.matches.at(-1)?.routeId).toBe(path);
  });

  it("redirects the base address to the default section (bookmarks and links to the old page keep working)", async () => {
    const router = createAppRouter(createMemoryHistory({ initialEntries: ["/app/organization/catalogs"] }));
    await router.load();
    expect(router.state.location.pathname).toBe("/app/organization/catalogs/countries");
  });

  it.each(SECTION_PATHS)("%s has its own direct address", async (segment) => {
    const path = `/app/organization/catalogs/${segment}`;
    const router = createAppRouter(createMemoryHistory({ initialEntries: [path] }));
    await router.load();
    expect(router.state.location.pathname).toBe(path);
    expect(router.state.matches.at(-1)?.routeId).toBe(path);
  });
});
