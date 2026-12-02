import { createMemoryHistory } from "@tanstack/react-router";
import { describe, expect, it } from "vitest";
import { createAppRouter } from "./router";

/** Phase C14b: PG-044 and PG-045 are registered routes (the catalogued route segment `catalogs` is a stable identifier, C-229). */
describe("organization catalogue routes", () => {
  it.each(["/app/organization/catalogs", "/app/organization/catalogs/dependencies"])("%s is a registered route", async (path) => {
    const router = createAppRouter(createMemoryHistory({ initialEntries: [path] }));
    await router.load();
    expect(router.state.location.pathname).toBe(path);
    const ids = router.state.matches.map((m) => m.routeId);
    expect(ids.at(-1)).toBe(path);
  });
});
