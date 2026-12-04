import { resetLanguageSource, setLanguageSource } from "@enterpriseforms/i18n";
import { OperationError } from "@enterpriseforms/app-runtime";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render, screen } from "@testing-library/react";
import type { ReactNode } from "react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

/**
 * Phase C14 (AC-C14-01, -03, -19): the support feature renders in French from its catalog — the shared error panel, the status
 * pages, the notifications inbox (sentences chosen by kind code, plurals, form names bidi-isolated) and the welcome guide.
 */

let capabilities: string[] = [];
const api = {
  notifications: { list: vi.fn(), read: vi.fn(), dismiss: vi.fn() },
  accessRequests: { approvable: vi.fn() },
  organization: { membershipRequests: vi.fn(), ownerProposals: vi.fn(), ownerRecoveryNotice: vi.fn() },
  security: { incidents: vi.fn() },
  preferences: { welcome: vi.fn(), updateWelcome: vi.fn() },
  dashboard: { forms: vi.fn() },
};

vi.mock("@enterpriseforms/app-runtime", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@enterpriseforms/app-runtime")>()),
  useApi: () => api,
  useSession: () => ({ session: { organizationDisplayName: "Northwind" }, hasCapability: (c: string) => capabilities.includes(c) }),
}));

vi.mock("@tanstack/react-router", () => ({
  useRouter: () => ({}),
  Link: ({ children, className, to }: { children: ReactNode; className?: string; to?: string }) => (
    <a className={className} href={to}>
      {children}
    </a>
  ),
}));

const { NotificationsPage } = await import("./NotificationsPage");
const { WelcomePage } = await import("./WelcomePage");
const { NotFoundPage, NoPermissionPage } = await import("./StatusPages");
const { ErrorPanel } = await import("../components/ErrorPanel");

const renderWith = (node: ReactNode) =>
  render(<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } })}>{node}</QueryClientProvider>);

beforeEach(() => {
  capabilities = [];
  Object.values(api).forEach((group) => Object.values(group).forEach((fn) => fn.mockReset()));
  setLanguageSource({ getLanguage: () => "fr", subscribe: () => () => undefined });
});

afterEach(() => resetLanguageSource());

describe("support in French", () => {
  it("the error panel renders its own text in French and keeps the code and correlation id", () => {
    const retry = vi.fn();
    const { unmount } = render(<ErrorPanel error={new OperationError({ type: "failed", operationId: "o-1", status: 503, errorCode: "STORE_UNAVAILABLE", retryable: true, correlationId: "c-1" })} onRetry={retry} />);
    expect(screen.getByRole("button", { name: "Réessayer" })).toBeInTheDocument();
    expect(screen.getByText("Code STORE_UNAVAILABLE · identifiant de corrélation c-1")).toBeInTheDocument();
    unmount();
    render(<ErrorPanel error={new OperationError({ type: "failed", operationId: "o-2", status: 403, errorCode: "FORBIDDEN", retryable: false })} />);
    expect(screen.getByText("L'Autorité d'autorisation a refusé cette demande. Rien n'a été modifié.")).toBeInTheDocument();
    expect(screen.getByRole("link", { name: "Retour au tableau de bord" })).toBeInTheDocument();
    expect(screen.getByText("Code FORBIDDEN")).toBeInTheDocument();
  });

  it("the status pages render in French", () => {
    const { unmount } = render(<NotFoundPage />);
    expect(screen.getByRole("heading", { name: "Page introuvable" })).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Aller au tableau de bord" })).toBeInTheDocument();
    unmount();
    render(<NoPermissionPage />);
    expect(screen.getByRole("heading", { name: "Aucune autorisation" })).toBeInTheDocument();
  });

  it("notifications read by kind code, an unknown kind reads as unavailable, form names are bidi-isolated and counts are pluralized", async () => {
    capabilities = ["records.discover", "security.administer"];
    api.notifications.list.mockResolvedValue({
      result: {
        items: [
          { userNotificationId: "n1", notificationKindName: "ShareGranted", targetAvailable: true, formRecordId: "r1", formDefinitionName: "Inspection", uploadSessionId: null, notificationCreatedOn: "2026-11-27T09:00:00Z", isRead: false },
          { userNotificationId: "n2", notificationKindName: "SomethingFromTheFuture", targetAvailable: false, formRecordId: null, formDefinitionName: null, uploadSessionId: null, notificationCreatedOn: "2026-11-27T08:00:00Z", isRead: true },
        ],
        nextCursor: null,
        incomplete: false,
      },
    });
    api.accessRequests.approvable.mockResolvedValue({ result: { items: [{}, {}], nextCursor: null } });
    api.security.incidents.mockImplementation((query: { status: string }) => Promise.resolve({ result: { items: [], totalCount: query.status === "Open" ? 1 : 0, pageStart: 1, pageSize: 5, nextToken: null, previousToken: null } }));
    renderWith(<NotificationsPage />);

    expect(await screen.findByText("Une fiche a été partagée avec vous")).toBeInTheDocument();
    expect(screen.getByText("Un élément n'est plus disponible")).toBeInTheDocument();
    expect(screen.getByText("Non lue :")).toBeInTheDocument();
    const formName = screen.getByText("Inspection");
    expect(formName.tagName).toBe("BDI");
    expect(formName).toHaveAttribute("dir", "auto");
    expect(screen.getByRole("heading", { name: "Notifications et tâches" })).toBeInTheDocument();
    expect(await screen.findByText("2 demandes attendent votre décision.")).toBeInTheDocument();
    expect(await screen.findByText("1 ouvert ou en cours d'enquête.")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Marquer comme lue" })).toBeInTheDocument();
  });

  it("the welcome guide renders in French with a pluralized form count", async () => {
    capabilities = ["forms.design"];
    api.preferences.welcome.mockResolvedValue({ result: { checklistDismissed: false, checklistDismissedOn: null, preferenceRevision: 4 } });
    api.dashboard.forms.mockResolvedValue({ result: { items: [{}, {}], totalCount: 2, pageStart: 1, pageSize: 5, nextToken: null, previousToken: null } });
    renderWith(<WelcomePage />);

    expect(await screen.findByText("2 formulaires sont à votre disposition.")).toBeInTheDocument();
    expect(screen.getByText(/Vous êtes connecté à l'organisation Northwind\. Vous pouvez concevoir des formulaires\./)).toBeInTheDocument();
    expect(await screen.findByRole("button", { name: "Masquer le guide du tableau de bord" })).toBeInTheDocument();
    expect(screen.getByText("5. Connexion avec une clé d'accès")).toBeInTheDocument();
  });
});
