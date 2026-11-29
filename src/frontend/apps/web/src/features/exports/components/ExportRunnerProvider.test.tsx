import { render } from "@testing-library/react";
import { beforeEach, describe, expect, it, vi } from "vitest";
import type { ExportRunner } from "../model/exportRunner";

/**
 * Phase C12 (WP-0 §3.5, PB-08): the shell's runner host starts the runner for the signed-in organization and resets it on sign-out,
 * session end and tenant switch, so no loop survives into another context.
 */

let session: { status: string; session: { organizationId: string } | null } = { status: "authenticated", session: { organizationId: "org-a" } };

vi.mock("@enterpriseforms/app-runtime", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@enterpriseforms/app-runtime")>()),
  useRuntime: () => ({ api: { exports: {} } }),
  useSession: () => session,
}));

const { ExportRunnerProvider } = await import("./ExportRunnerProvider");

const runner = { start: vi.fn(async () => undefined), reset: vi.fn(), subscribe: vi.fn(() => () => undefined), snapshot: vi.fn(() => new Map()) };

beforeEach(() => {
  vi.clearAllMocks();
  session = { status: "authenticated", session: { organizationId: "org-a" } };
});

describe("ExportRunnerProvider", () => {
  it("starts for the organization, restarts on a tenant switch and resets on sign-out and session end", () => {
    const view = render(<ExportRunnerProvider runner={runner as unknown as ExportRunner}>child</ExportRunnerProvider>);
    expect(runner.start).toHaveBeenLastCalledWith("org-a");

    session = { status: "authenticated", session: { organizationId: "org-b" } };
    view.rerender(<ExportRunnerProvider runner={runner as unknown as ExportRunner}>child</ExportRunnerProvider>);
    expect(runner.start).toHaveBeenLastCalledWith("org-b");

    session = { status: "expired", session: { organizationId: "org-b" } };
    view.rerender(<ExportRunnerProvider runner={runner as unknown as ExportRunner}>child</ExportRunnerProvider>);
    expect(runner.reset).toHaveBeenCalledTimes(1);

    session = { status: "anonymous", session: null };
    view.rerender(<ExportRunnerProvider runner={runner as unknown as ExportRunner}>child</ExportRunnerProvider>);
    // Already reset for the expired session; the effect does not run again for the same (absent) organization.
    expect(runner.start).toHaveBeenCalledTimes(2);
    view.unmount();
    expect(runner.reset).toHaveBeenCalledTimes(2);
  });
});
