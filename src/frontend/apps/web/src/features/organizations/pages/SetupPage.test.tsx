import type { OrganizationOverviewResponse } from "@enterpriseforms/api-client";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render, screen } from "@testing-library/react";
import type { ReactNode } from "react";
import { describe, expect, it, vi } from "vitest";

const available = { available: true, unavailableReason: null };
const overview = (over: Partial<OrganizationOverviewResponse> = {}): OrganizationOverviewResponse =>
  ({
    canManageConfiguration: true,
    canAdministerSecurity: false,
    organization: { status: available, organizationDisplayName: "Northwind", hasLogo: true, brandingRevision: 1 },
    members: { status: available, projectedMemberCount: 1, memberCountSource: "x", securityAdministratorCount: 0, securityAdministratorsCanManage: true },
    teams: { status: available, teamCount: 2 },
    dataProtection: { status: available, minimumFieldClassification: "Confidential", plaintextInternalFieldsPermitted: false, isUnreviewedDefault: true, securityPolicyRevision: 1 },
    authentication: {} as OrganizationOverviewResponse["authentication"],
    ...over,
  }) as OrganizationOverviewResponse;

let capabilities = ["organization.manage"];
const api = { organization: { overview: vi.fn(async () => ({ result: overview() })) }, regional: { settings: vi.fn(async () => ({ result: { isSystemDefault: false } })) } };

vi.mock("@enterpriseforms/app-runtime", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@enterpriseforms/app-runtime")>()),
  useApi: () => api,
  useSession: () => ({ hasCapability: (c: string) => capabilities.includes(c) }),
}));
vi.mock("@tanstack/react-router", () => ({ Link: ({ children }: { children: ReactNode }) => <span>{children}</span> }));
vi.mock("../components/OrganizationLayout", () => ({ OrganizationLayout: ({ title, children }: { title: string; children: ReactNode }) => (<><h1>{title}</h1>{children}</>) }));

const { SetupPage, setupSteps } = await import("./SetupPage");

describe("PG-064 organization setup", () => {
  it("derives each step's state from existing reads", () => {
    const states = Object.fromEntries(setupSteps(overview(), false).map((step) => [step.key, step.state]));
    expect(states).toMatchObject({ branding: "done", regional: "done", catalogues: "none", dataProtection: "todo", securityAdministrators: "todo", teams: "done", people: "todo" });
    // A part the server could not read is "unknown", never "done".
    const unreadable = setupSteps(overview({ teams: { status: { available: false, unavailableReason: "x" }, teamCount: null } }), undefined);
    expect(Object.fromEntries(unreadable.map((step) => [step.key, step.state]))).toMatchObject({ teams: "unknown", regional: "unknown" });
  });

  it("lists the steps with progress for an owner and nothing for anyone else", async () => {
    capabilities = ["organization.manage"];
    const client = () => new QueryClient({ defaultOptions: { queries: { retry: false } } });
    const { unmount } = render(<QueryClientProvider client={client()}><SetupPage /></QueryClientProvider>);
    expect(await screen.findByText("3 of 6 steps done")).toBeInTheDocument();
    unmount();
    capabilities = ["security.administer"];
    api.organization.overview.mockClear();
    render(<QueryClientProvider client={client()}><SetupPage /></QueryClientProvider>);
    expect(screen.getByText(/reserved|for organization owners/)).toBeInTheDocument();
    expect(api.organization.overview).not.toHaveBeenCalled();
  });
});
