// getByText normalizes whitespace (U+00A0 and U+202F become spaces), so text matchers below use plain spaces.
import type { TeamMemberResponse } from "@enterpriseforms/api-client";
import { resetLanguageSource, setLanguageSource } from "@enterpriseforms/i18n";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render, screen, within } from "@testing-library/react";
import type { PropsWithChildren, ReactNode } from "react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

const teams = { directory: vi.fn(), create: vi.fn() };

vi.mock("@enterpriseforms/app-runtime", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@enterpriseforms/app-runtime")>()),
  useApi: () => ({ teams }),
  useSession: () => ({ hasCapability: (c: string) => c === "organization.manage" }),
}));
vi.mock("@tanstack/react-router", () => ({
  Link: ({ children }: { children: ReactNode }) => <a href="#team">{children}</a>,
  useNavigate: () => vi.fn(),
}));
vi.mock("../../organizations", () => ({
  OrganizationLayout: ({ title, lead, actions, children }: PropsWithChildren<{ title: string; lead?: ReactNode; actions?: ReactNode }>) => (
    <main>
      <h1>{title}</h1>
      <p>{lead}</p>
      {actions}
      {children}
    </main>
  ),
}));

const { TeamsPage } = await import("./TeamsPage");
const { TeamRoster } = await import("../components/TeamRoster");

const french = { getLanguage: () => "fr", subscribe: () => () => undefined };

function renderTeams() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <TeamsPage />
    </QueryClientProvider>,
  );
}

beforeEach(() => {
  vi.clearAllMocks();
  teams.directory.mockResolvedValue({
    result: {
      canManage: true,
      sourceCode: "TEAM_DIRECTORY_BUSINESS_PROJECTION",
      source: "business projection of Authority team commands (RegisterTeam, AddTeamMember, RemoveTeamMember); confers nothing",
      teams: [
        { teamId: "0199a2b3-c4d5-7e6f-8123-456789abc001", teamName: "Équipe Nord", memberCount: 3, isActive: true, createdOn: "2026-10-03T10:00:00Z" },
        { teamId: "0199a2b3-c4d5-7e6f-8123-456789abc002", teamName: "Night shift", memberCount: 0, isActive: false, createdOn: "2026-10-04T10:00:00Z" },
      ],
    },
  });
});

afterEach(() => resetLanguageSource());

describe("teams in Canadian French (C14)", () => {
  it("renders the team directory in French: heading, accessible names, counts, states and the source statement; team names stay as entered", async () => {
    setLanguageSource(french);
    renderTeams();
    expect(screen.getByRole("heading", { level: 1, name: "Équipes" })).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Actualiser les équipes" })).toBeInTheDocument();
    expect(await screen.findByRole("button", { name: "Créer une équipe" })).toBeInTheDocument();
    expect(screen.getByText("Équipes (2)")).toBeInTheDocument();
    // P1 (G0 row 12): the provenance statement sits behind a disclosure; the table is in a section, not a card.
    expect(screen.getByText("Provenance de cette liste")).toBeInTheDocument();
    expect(screen.getByText(/^Source : projection métier des commandes d'équipe/)).toBeInTheDocument();
    expect(screen.getByRole("heading", { level: 2, name: "Équipes (2)" })).toBeInTheDocument();
    expect(document.querySelectorAll('[data-card-variant="plain"]')).toHaveLength(0);
    const table = screen.getByRole("table", { name: "Équipes" });
    expect(within(table).getByRole("columnheader", { name: "État" })).toBeInTheDocument();
    expect(within(table).getByText("Active")).toBeInTheDocument();
    expect(within(table).getByText("Inactive")).toBeInTheDocument();
    expect(within(table).getByText("Night shift")).toBeInTheDocument(); // user-entered names are never translated
    expect(screen.queryByText("Teams")).not.toBeInTheDocument();
  });

  it("renders the same directory in English when the interface language is English", async () => {
    renderTeams();
    expect(screen.getByRole("heading", { level: 1, name: "Teams" })).toBeInTheDocument();
    expect(await screen.findByText("Teams (2)")).toBeInTheDocument();
    expect(screen.getByText("Where this list comes from")).toBeInTheDocument();
    expect(screen.getByText(/^Source: business projection of Authority team commands/)).toBeInTheDocument();
  });

  it("renders the roster in French, including the remove button's accessible name", () => {
    setLanguageSource(french);
    const members: TeamMemberResponse[] = [
      { userId: "0199a2b3-c4d5-7e6f-8123-456789abcde1", displayName: "Casey Clerk", memberSince: "2026-10-03T10:00:00Z", authorityCommandId: "0199a2b3-c4d5-7e6f-8123-456789abcdf1" },
      { userId: "0199a2b3-c4d5-7e6f-8123-456789abcde2", displayName: "Forged Row", memberSince: "2026-10-03T10:00:00Z", authorityCommandId: null },
    ];
    render(<TeamRoster members={members} canManage onRemove={vi.fn()} />);
    const table = screen.getByRole("table", { name: "Membres de l'équipe" });
    expect(within(table).getByRole("columnheader", { name: "Membre depuis" })).toBeInTheDocument();
    expect(within(within(table).getByRole("row", { name: /Forged Row/ })).getByText("Ligne de projection non vérifiée")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Retirer Casey Clerk de l'équipe" })).toBeInTheDocument();
  });
});
