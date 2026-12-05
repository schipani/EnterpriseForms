import type { OrganizationOverviewResponse } from "@enterpriseforms/api-client";
import { resetLanguageSource, setLanguageSource } from "@enterpriseforms/i18n";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render, screen, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import type { ReactNode } from "react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

/** French rendering of the organizations feature (Phase C14 AC-C14-01/03): catalog text, plurals, accessible names, codes. */

const organization = { branding: vi.fn(), updateBranding: vi.fn(), uploadLogo: vi.fn(), ownerRecoveryNotice: vi.fn(), objectToOwnerRecovery: vi.fn() };
let capabilities: string[] = ["organization.manage"];

vi.mock("@enterpriseforms/app-runtime", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@enterpriseforms/app-runtime")>()),
  useApi: () => ({ organization }),
  useSession: () => ({ hasCapability: (c: string) => capabilities.includes(c), refresh: vi.fn() }),
}));
vi.mock("@tanstack/react-router", () => ({
  Link: ({ to, children, className }: { to: string; children: ReactNode; className?: string }) => <a href={to} className={className}>{children}</a>,
  useRouterState: ({ select }: { select: (state: { location: { pathname: string } }) => unknown }) => select({ location: { pathname: "/app/organization" } }),
}));

const { OrganizationLayout, organizationNavigation } = await import("./components/OrganizationLayout");
const { OverviewAggregateCards, SecurityAdministratorsOverviewCard } = await import("./components/OverviewCards");
const { OwnerRecoveryNotice } = await import("./components/OwnerRecoveryNotice");
const { OrganizationTextSizeCard } = await import("./components/OrganizationTextSizeCard");
const { BrandingPage, SaveFailure } = await import("./pages/BrandingPage");
const { OperationError } = await import("@enterpriseforms/app-runtime");

const branding = {
  organizationDisplayName: "Northwind",
  hasLogo: false,
  logoAlternativeText: null,
  primaryButtonBackgroundColor: "#111111",
  primaryButtonForegroundColor: "#FFFFFF",
  secondaryButtonBackgroundColor: "#FFFFFF",
  secondaryButtonForegroundColor: "#111111",
  secondaryButtonBorderColor: "#111111",
  organizationDefaultTextScalePercent: 100,
  organizationColorMode: "Light",
  brandingRevision: 3,
};

const available = { available: true, unavailableReason: null };
const overview: OrganizationOverviewResponse = {
  canManageConfiguration: true,
  canAdministerSecurity: false,
  organization: { status: available, organizationDisplayName: "Northwind Légal", hasLogo: true, brandingRevision: 3 },
  members: { status: available, projectedMemberCount: 5, memberCountSourceCode: "MEMBER_COUNT_SIGNED_IN_PROJECTION", memberCountSource: "business projection: identities that have signed in to this organization", securityAdministratorCount: 1, securityAdministratorsCanManage: false },
  teams: { status: { available: false, unavailableReason: "the business projection could not be read" }, teamCount: null },
  dataProtection: { status: available, minimumFieldClassification: "Internal", plaintextInternalFieldsPermitted: true, isUnreviewedDefault: true, securityPolicyRevision: 1 },
  authentication: { authenticationRequirementName: "PasswordlessFederated", authenticationRolloutStatus: "NotEnforced", statusExplanation: "Sign-in is delegated; FIDO2 enforcement awaits PB-08." },
};

function withClient(node: ReactNode) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } });
  return render(<QueryClientProvider client={client}>{node}</QueryClientProvider>);
}

beforeEach(() => {
  vi.clearAllMocks();
  capabilities = ["organization.manage"];
  setLanguageSource({ getLanguage: () => "fr", subscribe: () => () => undefined });
  organization.branding.mockResolvedValue({ result: branding });
  vi.stubGlobal("ResizeObserver", class { observe() {} unobserve() {} disconnect() {} });
});

afterEach(() => resetLanguageSource());

describe("organizations in French", () => {
  it("renders the server contrast refusal by its reason and server pair key, with a plural count", () => {
    const refusal = (pairKey: string, failedPairCount: number) => new OperationError({ type: "failed", operationId: "op", status: 422, errorCode: "THEME_CONTRAST_FAILED", retryable: false, problem: { title: "THEME_CONTRAST_FAILED", detail: "English detail", reason: "CONTRAST_PAIR_BELOW_MINIMUM", reason_parameters: { pairKey, ratio: 2.5, required: 4.5, failedPairCount } } as never });
    const { container, rerender } = render(<SaveFailure error={refusal("secondaryButtonBorderSurface", 2)} />);
    expect(container).toHaveTextContent(/bordure du bouton secondaire par rapport à la surface/);
    expect(container).toHaveTextContent(/(2 paires échouent)/);
    expect(container).not.toHaveTextContent("English detail");
    rerender(<SaveFailure error={refusal("somethingNew", 1)} />);
    expect(container).toHaveTextContent(/somethingNew/);
    expect(container).toHaveTextContent(/(1 paire échoue)/);
  });

  it("labels the administration navigation in French with stable, language-independent ids", () => {
    render(
      <OrganizationLayout title="Vue d'ensemble">
        <p>contenu</p>
      </OrganizationLayout>,
    );
    const nav = screen.getByRole("navigation", { name: "Organisation" });
    const headings = within(nav).getAllByRole("heading", { level: 2 });
    expect(headings.map((h) => h.textContent)).toEqual(["Organisation", "Apparence et localisation", "Sécurité et gouvernance"]);
    expect(headings[0]!.id).toBe("organization-nav-organization");
    expect(within(nav).getByRole("link", { name: "Paramètres régionaux" })).toHaveAttribute("href", "/app/organization/regional");
    expect(within(nav).getByRole("link", { name: "Protection des données" })).toBeInTheDocument();
  });

  it("resolves navigation labels when built, not when the module loaded", () => {
    expect(organizationNavigation((c) => c === "security.administer").flatMap((g) => g.items.map((i) => i.label))).toEqual(["Vue d'ensemble", "Personnes", "Équipes", "Protection des données", "Administrateurs de la sécurité", "Récupération des phrases de passe", "Approbations de recherche", "Conservation et suspensions pour litige"]);
    resetLanguageSource();
    expect(organizationNavigation((c) => c === "security.administer")[0]!.title).toBe("Organization");
  });

  it("explains a missing permission in French", () => {
    capabilities = [];
    render(
      <OrganizationLayout title="x">
        <p>contenu</p>
      </OrganizationLayout>,
    );
    expect(screen.getByText("Aucune autorisation")).toBeInTheDocument();
    expect(screen.getByText(/réservée aux propriétaires de l'organisation/)).toBeInTheDocument();
    expect(screen.queryByRole("navigation")).not.toBeInTheDocument();
  });

  it("renders the overview cards in French, codes from the catalog and the server's English reason marked as English", () => {
    render(<OverviewAggregateCards overview={overview} />);
    const members = screen.getByRole("region", { name: "Membres et rôles" });
    expect(within(members).getByText("Personnes vues dans cette organisation")).toBeInTheDocument();
    expect(within(members).getByText(/Source du nombre de membres : projection métier/)).toBeInTheDocument();
    expect(screen.getByText("Connexion fédérée sans mot de passe")).toBeInTheDocument();
    expect(screen.getByText("Non appliquée — en attente de PB-08")).toBeInTheDocument();
    expect(screen.getByText(/aucun mot de passe d'application n'existe/)).toBeInTheDocument();
    expect(screen.getByText("Northwind Légal").tagName).toBe("BDI");
    const teams = screen.getByRole("region", { name: "Équipes" });
    expect(within(teams).getByText("Non disponible")).toBeInTheDocument();
    expect(within(teams).getByText("the business projection could not be read")).toHaveAttribute("lang", "en");
    expect(within(teams).getByRole("link", { name: "Ouvrir Équipes" })).toBeInTheDocument();
  });

  it("renders an unavailable part and the authentication explanation by their codes (phase 6), ignoring the English text", () => {
    render(
      <OverviewAggregateCards
        overview={{
          ...overview,
          teams: { status: { available: false, unavailableReason: "English reason", unavailableReasonCode: "BUSINESS_PROJECTION_UNREADABLE" }, teamCount: null },
          authentication: { ...overview.authentication, authenticationRolloutStatus: "SomethingNew", statusExplanation: "English explanation", statusExplanationCode: "PASSWORDLESS_FEDERATED_FIDO2_NOT_ENFORCED" },
        }}
      />,
    );
    const teams = screen.getByRole("region", { name: "Équipes" });
    expect(within(teams).getByText(/^La projection métier n'a pas pu être lue/)).toBeInTheDocument();
    expect(within(teams).queryByText("English reason")).not.toBeInTheDocument();
    expect(screen.getByText(/^La connexion est déléguée au fournisseur d'identité/)).toBeInTheDocument();
    expect(screen.queryByText("English explanation")).not.toBeInTheDocument();
  });

  it("shows an unknown rollout status as its code, and the server explanation marked English", () => {
    render(<OverviewAggregateCards overview={{ ...overview, authentication: { authenticationRequirementName: "PasswordlessFederated", authenticationRolloutStatus: "SomethingNew", statusExplanation: "A new state." } }} />);
    expect(screen.getByText("SomethingNew")).toBeInTheDocument();
    expect(screen.getByText("A new state.")).toHaveAttribute("lang", "en");
  });

  it("renders the Security Administrators overview card in French", () => {
    render(<SecurityAdministratorsOverviewCard roster={{ administrators: [], candidates: [], canManage: false, appointmentOperational: false } as never} unavailableReason={null} />);
    expect(screen.getByRole("region", { name: "Administrateurs de la sécurité" })).toBeInTheDocument();
    expect(screen.getByText("Aucun administrateur de la sécurité")).toBeInTheDocument();
    expect(screen.getByRole("link", { name: "Ouvrir Administrateurs de la sécurité" })).toBeInTheDocument();
  });

  it("renders the owner recovery notice in French with a plural character count and untranslated names", async () => {
    const user = userEvent.setup();
    organization.ownerRecoveryNotice.mockResolvedValue({
      result: {
        canObject: true,
        case: {
          caseId: "c-1",
          incidentReference: "INC-4411",
          justification: "Both owners left the company.",
          openedOn: "2026-11-01T10:00:00Z",
          waitingPeriodEndsOn: "2026-11-04T10:00:00Z",
          approvalsRecorded: 2,
          approvalsRequired: 3,
          subjects: [
            { role: "Replacement", authorityUserId: "u-1", displayName: "Robin Replacement", isNewIdentity: true, unavailabilityReason: null },
            { role: "DeclaredUnavailable", authorityUserId: "u-2", displayName: "Lee Leaver", isNewIdentity: false, unavailabilityReason: "LeftOrganization" },
          ],
        },
      },
    });
    withClient(<OwnerRecoveryNotice />);
    expect(await screen.findByRole("heading", { name: "Dossier de récupération des propriétaires en cours" })).toBeInTheDocument();
    expect(screen.getByText("2 sur 3")).toBeInTheDocument();
    expect(screen.getByText("Both owners left the company.")).toBeInTheDocument();
    expect(screen.getByText("Robin Replacement").tagName).toBe("BDI");
    await user.click(screen.getByRole("button", { name: "S'opposer à cette récupération" }));
    const reason = screen.getByRole("textbox", { name: /Pourquoi vous opposez-vous/ });
    await user.type(reason, "x");
    expect(screen.getByText(/^1 caractère sur 500\./)).toBeInTheDocument();
    expect(screen.getByText("Saisissez de 10 à 500 caractères.")).toBeInTheDocument();
    await user.type(reason, "y");
    expect(screen.getByText(/^2 caractères sur 500\./)).toBeInTheDocument();
    expect(screen.getByRole("checkbox", { name: /authentification renforcée réservée au développement/ })).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Enregistrer l'opposition" })).toBeDisabled();
  });

  it("renders branding in French, including the logo picker's accessible name and a contrast failure", async () => {
    const user = userEvent.setup();
    withClient(<BrandingPage />);
    expect(await screen.findByRole("button", { name: "Enregistrer l'image de marque" })).toBeInTheDocument();
    expect(screen.getByLabelText("Choisir un logo PNG")).toBeInTheDocument();
    expect(screen.getByText("Seuil de contraste atteint")).toBeInTheDocument();
    const primaryText = screen.getByRole("textbox", { name: /Texte du bouton principal/ });
    await user.clear(primaryText);
    await user.type(primaryText, "#111111");
    expect(screen.getByText("Ces couleurs n'atteignent pas le seuil de contraste")).toBeInTheDocument();
    expect(screen.getByText(/^libellé du bouton principal : /)).toBeInTheDocument();
  });

  it("tells a non-owner in French that branding is reserved to owners", () => {
    capabilities = ["security.administer"];
    withClient(<BrandingPage />);
    expect(screen.getByText("Réservé aux propriétaires de l'organisation")).toBeInTheDocument();
  });

  it("renders the default text size card in French, read only for a non-owner", async () => {
    capabilities = ["security.administer"];
    withClient(<OrganizationTextSizeCard />);
    const select = await screen.findByRole("combobox", { name: "Taille du texte par défaut de l'organisation" });
    expect(select).toBeDisabled();
    expect(select).toHaveTextContent("100 % (par défaut)");
    expect(screen.getByText("Seul un propriétaire de l'organisation peut modifier la taille du texte par défaut.")).toBeInTheDocument();
  });
});
