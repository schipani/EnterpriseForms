import type { MembershipRequestResponse, OrganizationMemberResponse, UserProfileResponse } from "@enterpriseforms/api-client";
import { resetLanguageSource, setLanguageSource } from "@enterpriseforms/i18n";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render, screen, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import type { ReactNode } from "react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

/**
 * French rendering of the identity feature (Phase C14 AC-C14-01/03): visible text, accessible names and plurals come from the
 * French catalog; user data (names, identities, reasons) is shown unchanged.
 */

const session = { status: "anonymous", identityProviderKind: "TestIdentityProvider", loginWithPersona: vi.fn(), refresh: vi.fn() };
const api = {
  session: {
    personas: vi.fn(async () => ({
      result: [{ personaKey: "dev-owner", displayName: "Avery Owner", organizationDisplayName: "Northwind", organizationRoles: ["OrganizationOwner", "Designer"] }],
    })),
  },
};

vi.mock("@enterpriseforms/app-runtime", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@enterpriseforms/app-runtime")>()),
  useSession: () => session,
  useApi: () => api,
}));

vi.mock("@tanstack/react-router", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@tanstack/react-router")>()),
  useNavigate: () => vi.fn(),
  Navigate: () => null,
  Link: ({ children }: { children: ReactNode }) => <a href="#link">{children}</a>,
}));

globalThis.ResizeObserver ??= class {
  observe() {}
  unobserve() {}
  disconnect() {}
} as unknown as typeof ResizeObserver;

const { LoginPage } = await import("../pages/LoginPage");
const { MemberTable, describeRemaining, providerName } = await import("../components/MemberTable");
const { ProfileForm } = await import("../components/ProfileForm");
const { RequestDetailsDialog } = await import("../components/MembershipRequestDialogs");
const { subjectProblem } = await import("../components/AddUserDialog");

function wrap(node: ReactNode) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(<QueryClientProvider client={client}>{node}</QueryClientProvider>);
}

beforeEach(() => {
  setLanguageSource({ getLanguage: () => "fr", subscribe: () => () => undefined });
});

afterEach(() => resetLanguageSource());

const member = (over: Partial<OrganizationMemberResponse>): OrganizationMemberResponse => ({
  identityIssuer: "https://test-idp.enterpriseforms.invalid",
  firstSeenOn: null,
  teams: [],
  isCurrentUser: false,
  lastSignedInOn: null,
  disabledOn: null,
  userId: "u",
  displayName: "",
  identitySubject: "dev",
  authorityRoles: [],
  signInStatus: "NeverSignedIn",
  availableActions: [],
  membershipState: "Enabled",
  ...over,
});

describe("identity in French", () => {
  it("renders the sign-in page and the persona buttons in French, with role codes shown by their French names", async () => {
    wrap(<LoginPage />);
    expect(screen.getByRole("heading", { name: "Se connecter" })).toBeInTheDocument();
    expect(screen.getByText("Développement seulement")).toBeInTheDocument();
    const button = await screen.findByRole("button", { name: "Se connecter en tant que Avery Owner (dev-owner)" });
    expect(button).toHaveTextContent("Se connecter en tant que Avery");
    expect(screen.getByText(/Northwind · Propriétaire de l'organisation, Concepteur/)).toBeInTheDocument();
  });

  it("renders the People table in French: headers, badges, accessible names and action menu", async () => {
    const user = userEvent.setup();
    render(
      <MemberTable
        rolesAvailable
        onAction={() => undefined}
        members={[
          member({ userId: "u1", identitySubject: "dev-owner", displayName: "Avery Owner", authorityRoles: ["OrganizationOwner"], isCurrentUser: true }),
          member({ userId: "u2", displayName: "Sam Security", authorityRoles: ["SecurityAdministrator"], membershipState: "Disabled", availableActions: ["GrantDesigner", "EnableMembership"] }),
        ]}
      />,
    );
    const table = screen.getByRole("table", { name: "Personnes" });
    expect(within(table).getAllByRole("columnheader").map((h) => h.textContent)).toEqual(["Personne", "Rôles", "Appartenance", "Présence", "Équipes", "Actions"]);
    expect(within(table).getByText("Propriétaire")).toBeInTheDocument();
    expect(within(table).getByText("Administrateur de la sécurité")).toBeInTheDocument();
    expect(within(table).getByText("Désactivée")).toBeInTheDocument();
    expect(within(table).getByText("(vous)")).toBeInTheDocument();
    expect(within(table).getByText("dev-owner · Fournisseur d'identité de test")).toBeInTheDocument();
    await user.click(screen.getByRole("button", { name: "Actions pour Sam Security" }));
    expect(screen.getAllByRole("menuitem").map((item) => item.textContent)).toEqual(["Nommer concepteur", "Réactiver l'appartenance"]);
    expect(screen.getByRole("menuitem", { name: "Nommer concepteur : Sam Security" })).toBeInTheDocument();
  });

  it("uses French plural forms for the recovery countdown", () => {
    const now = Date.parse("2026-11-01T00:00:00Z");
    expect(describeRemaining(now + 20_000, now)).toBe("moins d'une minute");
    expect(describeRemaining(now + 60_000, now)).toBe("environ 1 minute");
    expect(describeRemaining(now + 5 * 60_000, now)).toBe("environ 5 minutes");
    expect(describeRemaining(now + 60 * 60_000, now)).toBe("environ 1 heure");
    expect(describeRemaining(now + 12 * 24 * 60 * 60_000, now)).toBe("environ 12 jours");
  });

  it("explains identity problems in French and keeps product names untranslated", () => {
    expect(subjectProblem("https://login.microsoftonline.com/x/v2.0", "nia@contoso.example")).toBe("Utilisez l'ID d'objet de la personne, et non une adresse de courriel.");
    expect(subjectProblem("https://login.microsoftonline.com/x/v2.0", " ")).toBe("Entrez l'identité de la personne.");
    expect(providerName("https://login.microsoftonline.com/x/v2.0")).toBe("Microsoft Entra ID");
  });

  it("renders the profile form in French without altering the person's own text", () => {
    const profile: UserProfileResponse = {
      userId: "u1",
      displayName: "Avery Owner",
      identityDisplayName: "Avery O.",
      displayNameOverridden: true,
      preferredName: null,
      jobTitle: null,
      profileRevision: 1,
      profileModifiedOn: null,
      identityIssuer: "https://login.microsoftonline.com/11111111-2222-3333-4444-555555555555/v2.0",
      identitySubject: "0f1e2d3c-4b5a-6978-8796-a5b4c3d2e1f0",
      isCurrentUser: true,
      canEdit: true,
    };
    render(<ProfileForm profile={profile} busy={false} onSubmit={() => undefined} onCancel={() => undefined} />);
    expect(screen.getByLabelText(/Nom affiché/)).toHaveValue("Avery Owner");
    expect(screen.getByLabelText("Titre du poste")).toBeInTheDocument();
    expect(document.body.textContent).toContain("indique actuellement « Avery O. »"); // the person's name is inserted unchanged
    expect(screen.getByText("0f1e2d3c-4b5a-6978-8796-a5b4c3d2e1f0 · Microsoft Entra ID")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Enregistrer le profil" })).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Annuler" })).toBeInTheDocument();
  });

  it("renders the request details dialog in French, with status codes by their French labels", () => {
    const request = {
      requestId: "r1",
      requestDigest: "d",
      displayNameHint: "Nia External",
      subjectIdentifier: "dev-nia",
      issuerUri: "https://test-idp.enterpriseforms.invalid",
      initialRoleName: null,
      reason: "joins intake",
      requestState: "Pending",
      requestedByDisplayName: "Avery Owner",
      requestedOn: "2026-11-01T10:00:00Z",
      expiresOn: "2026-11-08T10:00:00Z",
      cancelledOn: null,
      decidedOn: null,
      decisionReason: null,
      replacesRequestId: null,
      replacedByRequestId: null,
      canChange: true,
    } as unknown as MembershipRequestResponse;
    render(<RequestDetailsDialog request={request} onClose={() => undefined} />);
    const dialog = screen.getByRole("dialog", { name: "Détails de la demande : Nia External" });
    expect(within(dialog).getByText("En attente des opérateurs")).toBeInTheDocument();
    expect(within(dialog).getByText("Rôle initial")).toBeInTheDocument();
    expect(within(dialog).getByText("Aucun")).toBeInTheDocument();
    expect(within(dialog).getByText("joins intake")).toBeInTheDocument(); // user-entered reason, never translated
    expect(within(dialog).getAllByRole("button", { name: "Fermer" }).length).toBeGreaterThan(0);
  });
});
