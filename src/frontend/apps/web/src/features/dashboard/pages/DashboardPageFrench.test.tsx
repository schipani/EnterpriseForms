import { resetLanguageSource, setLanguageSource } from "@enterpriseforms/i18n";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render, screen, within } from "@testing-library/react";
import type { ReactNode } from "react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

/**
 * Phase C14 (AC-C14-01, -06, -19): the dashboard renders in French from its catalog. Codes (upload status, activity category and
 * outcome) are rendered by code; the stored activity description is immutable evidence shown unaltered and marked `lang="en"`;
 * form names are bidi-isolated and never translated.
 */

const page = <T,>(items: T[], extra: Record<string, unknown> = {}) => ({ items, totalCount: items.length, pageStart: items.length ? 1 : 0, pageSize: 15, nextToken: null, previousToken: null, ...extra });
const bucket = (date: string) => ({ bucketStartDate: date, bucketDayCount: 1 });

const api = {
  dashboard: { recordStatistics: vi.fn(), uploadStatistics: vi.fn(), uploads: vi.fn(), activity: vi.fn(), forms: vi.fn() },
  records: { list: vi.fn() },
  preferences: { welcome: vi.fn(), updateWelcome: vi.fn() },
};

vi.mock("@enterpriseforms/app-runtime", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@enterpriseforms/app-runtime")>()),
  useApi: () => api,
  useSession: () => ({ session: { displayName: "Olivia Owner", organizationDisplayName: "Acme" }, hasCapability: (capability: string) => capability === "records.discover" }),
}));

vi.mock("@tanstack/react-router", () => ({
  Link: ({ children, to, className, ...rest }: { children: ReactNode; to: string; className?: string; "aria-label"?: string }) => (
    <a href={to} className={className} aria-label={rest["aria-label"]}>
      {children}
    </a>
  ),
}));

const { DashboardPage } = await import("./DashboardPage");

beforeEach(() => {
  vi.clearAllMocks();
  setLanguageSource({ getLanguage: () => "fr", subscribe: () => () => undefined });
  api.preferences.welcome.mockResolvedValue({ result: { checklistDismissed: false, checklistDismissedOn: null, preferenceRevision: 1 } });
  api.dashboard.recordStatistics.mockResolvedValue({
    result: { scopeStatementCode: "DASHBOARD_RECORD_SCOPE", accessibleRecordCount: 4, draftRecordCount: 3, submittedRecordCount: 1, archivedRecordCount: 2, otherStatusRecordCount: 0, unavailableRecordCount: 1, periodDays: 30, timeZoneId: "Etc/UTC", activity: [{ ...bucket("2026-10-30"), createdRecordCount: 2, submittedRecordCount: 1 }], authorizationRevision: 3, scopeStatement: "Counts cover every top-level record you can discover." },
  });
  api.dashboard.uploadStatistics.mockResolvedValue({ result: { periodDays: 30, timeZoneId: "Etc/UTC", totalUploadCount: 1, inProgressUploadCount: 0, completedUploadCount: 1, failedUploadCount: 0, cancelledUploadCount: 0, activity: [{ ...bucket("2026-10-30"), inProgressUploadCount: 0, completedUploadCount: 1, failedUploadCount: 0, cancelledUploadCount: 0 }] } });
  api.dashboard.uploads.mockResolvedValue({ result: page([{ uploadSessionId: "u-1", formRecordId: "r-1", originalFileName: "contract.pdf", sessionState: "Committed", statusGroup: "Completed", sessionCreatedOn: "2026-10-30T10:00:00Z", declaredSizeBytes: 2048, failureReasonCode: null }]) });
  api.dashboard.activity.mockResolvedValue({ result: page([{ auditEventId: "a1", eventOccurredOn: "2026-10-30T09:00:00Z", eventCategory: "Record", eventAction: "RECORD_CREATED", eventOutcome: "Success", actorUserId: null, actorDisplayName: null, eventDescription: "Record created", correlationIdentifier: "c", fileAttachmentId: null, targetEntityId: null }], { availableCategories: ["Record"] }) });
  api.dashboard.forms.mockResolvedValue({ result: page([{ formDefinitionId: "f1", formDefinitionName: "Case intake", formDefinitionDescription: "", lifecycleStatus: "Active", currentVersionNumber: 2, currentFormVersionId: "v", hasDraft: false, canDesign: false, canCreateRecord: true, modifiedOn: "2026-10-30T09:00:00Z" }]) });
  api.records.list.mockResolvedValue({ result: { items: [{ formRecordId: "r1", formDefinitionId: "f1", formDefinitionName: "Case intake", recordStatus: "Draft", createdOn: "2026-10-30T09:00:00Z", modifiedOn: "2026-10-30T09:00:00Z", parentFormRecordId: null, projectionVerified: false, recordReference: "REC-0000AAAA", createdByCurrentUser: true, canEdit: true }], authorizationRevision: 3, continuationToken: null, totalCount: 1, pageStart: 1, pageSize: 15, previousToken: null, availableForms: [], unavailableRecordCount: 0, unavailableRecordIds: [], sortBy: "modifiedOn", sortDirection: "desc" } });
});

afterEach(() => resetLanguageSource());

function renderDashboard() {
  return render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <DashboardPage />
    </QueryClientProvider>,
  );
}

describe("DashboardPage in French", () => {
  it("renders the header, KPIs, charts and sections from the French catalog", async () => {
    renderDashboard();
    expect(screen.getByRole("heading", { name: "Bienvenue, Olivia Owner" })).toBeInTheDocument();
    expect(await screen.findByRole("table", { name: "Liste de mes fiches" })).toBeInTheDocument();
    expect(screen.getByText("Fiches accessibles")).toBeInTheDocument();
    expect(screen.getByText("2 archivées")).toBeInTheDocument();
    expect(screen.getByText("1 fiche accessible n'a pas de détails de liste et n'est pas comptée. Ouvrez Mes fiches pour la vérifier.")).toBeInTheDocument();
    expect(screen.getByRole("list", { name: /Fiches par état/ })).toBeInTheDocument();
    expect(screen.getByText(/^Les totaux couvrent toutes les fiches de premier niveau/)).toBeInTheDocument();
    expect(screen.getByRole("region", { name: "Mes fiches" })).toBeInTheDocument();
    expect(screen.getByRole("region", { name: "Formulaires autorisés" })).toBeInTheDocument();
    expect(screen.getByRole("search", { name: /^Filtrer\s:\sActivité de téléversement$/ })).toBeInTheDocument();
    expect(await screen.findByText("Vous êtes nouveau ? Commencez par le guide de bienvenue")).toBeInTheDocument();
    // Per-widget refresh controls (owner decision 2026-12-12) are named in French.
    for (const name of ["Actualiser Résumé", "Actualiser le graphique Fiches par état", "Actualiser Mes fiches", "Actualiser Formulaires autorisés"]) {
      expect(screen.getByRole("button", { name })).toBeInTheDocument();
    }
    expect(screen.getAllByRole("button", { name: /^Actualiser / })).toHaveLength(8);
  });

  it("renders codes by code, marks the stored activity description as English evidence and isolates form names", async () => {
    renderDashboard();
    const activity = await screen.findByRole("table", { name: "Liste de l'activité personnelle récente" });
    expect(within(activity).getByText("Fiche")).toBeInTheDocument();
    expect(within(activity).getByText("Réussi")).toBeInTheDocument();
    // The stored description is immutable evidence: shown unaltered and marked English (audit feature's AuditEvidenceText).
    expect(within(activity).getByText("Record created")).toHaveAttribute("lang", "en");

    const uploads = await screen.findByRole("table", { name: "Liste de l'activité de téléversement" });
    expect(within(uploads).getByText("Terminé")).toBeInTheDocument();
    expect(within(uploads).getByText(/Ko$/)).toBeInTheDocument();

    const forms = await screen.findByRole("table", { name: "Liste des formulaires autorisés" });
    const name = within(forms).getByText("Case intake");
    expect(name.tagName).toBe("BDI");
    expect(name).toHaveAttribute("dir", "auto");
    expect(within(forms).getByRole("link", { name: "Nouvelle fiche pour Case intake" })).toHaveTextContent("Nouvelle fiche");
    const records = screen.getByRole("table", { name: "Liste de mes fiches" });
    expect(within(records).getByText("Case intake").tagName).toBe("BDI");
  });
});
