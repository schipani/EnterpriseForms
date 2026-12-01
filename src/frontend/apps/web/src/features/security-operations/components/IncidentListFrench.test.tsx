import { resetLanguageSource, setLanguageSource } from "@enterpriseforms/i18n";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render, screen, within } from "@testing-library/react";
import type { ReactNode } from "react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

const security = { incidents: vi.fn() };

vi.mock("@enterpriseforms/app-runtime", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@enterpriseforms/app-runtime")>()),
  useApi: () => ({ security }),
}));
vi.mock("@tanstack/react-router", () => ({ Link: ({ children, "aria-label": label }: { children: ReactNode; "aria-label"?: string }) => <a href="#incident" aria-label={label}>{children}</a> }));

const { IncidentList } = await import("./IncidentList");
const { detectionSourceLabel, incidentTypeLabel, severityOf, statusOf } = await import("./incidentModel");

const french = { getLanguage: () => "fr-CA", subscribe: () => () => undefined };

function renderList() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <IncidentList />
    </QueryClientProvider>,
  );
}

beforeEach(() => {
  vi.clearAllMocks();
  security.incidents.mockResolvedValue({
    result: {
      items: [
        {
          securityIncidentId: "0199a2b3-c4d5-7e6f-8123-456789abc001", incidentReference: "INC-0A1B2C3D", incidentTypeName: "ConfirmedIntegrityMismatch", incidentSeverityName: "Critical", incidentStatusName: "FalsePositive",
          firstDetectedOn: "2026-06-01T12:00:00Z", lastDetectedOn: "2026-06-01T12:00:00Z", occurrenceCount: 2, recordScoped: true, recordWithheld: true, formRecordId: null, recordReference: null, assignedToUserId: null, assignedToDisplayName: null,
        },
        {
          securityIncidentId: "0199a2b3-c4d5-7e6f-8123-456789abc002", incidentReference: "INC-0A1B2C3E", incidentTypeName: "SomeFutureType", incidentSeverityName: "Severe", incidentStatusName: "Open",
          firstDetectedOn: "2026-06-01T12:00:00Z", lastDetectedOn: "2026-06-01T12:00:00Z", occurrenceCount: 1, recordScoped: false, recordWithheld: false, formRecordId: null, recordReference: null, assignedToUserId: null, assignedToDisplayName: "Dana Admin",
        },
      ],
      totalCount: 2, pageStart: 1, pageSize: 15, previousToken: null, nextToken: null,
    },
  });
});

afterEach(() => resetLanguageSource());

describe("security incident vocabulary by code (C14)", () => {
  it("renders incident codes in the interface language and shows an unknown code as itself (never a catalog key)", () => {
    expect(incidentTypeLabel("IntegrityQuarantine")).toBe("Integrity quarantine");
    setLanguageSource(french);
    expect(incidentTypeLabel("IntegrityQuarantine")).toBe("Quarantaine d'intégrité");
    expect(severityOf("High")).toEqual({ label: "Élevée", tone: "warning" });
    expect(statusOf("FalsePositive")).toEqual({ label: "Faux positif", tone: "neutral" });
    expect(detectionSourceLabel("DocumentVersionDownload")).toBe("Téléchargement d'une version de document");
    expect(incidentTypeLabel("SomeFutureType")).toBe("SomeFutureType");
    expect(statusOf("Reopened")).toEqual({ label: "Reopened", tone: "neutral" });
    expect(detectionSourceLabel("Unknown")).not.toContain("securityOperations.");
  });
});

describe("IncidentList in Canadian French (C14)", () => {
  it("renders filters, headers, codes, states and accessible names in French; references and names stay as they are", async () => {
    setLanguageSource(french);
    renderList();
    expect(screen.getByRole("search", { name: "Rechercher : incidents de sécurité" })).toBeInTheDocument();
    expect(screen.getByRole("textbox", { name: "Rechercher" })).toHaveAttribute("placeholder", "INC-…, REC-… ou identifiant");
    const table = await screen.findByRole("table", { name: "Incidents de sécurité" });
    for (const header of ["Incident", "Dernière détection", "Type", "Gravité", "Fiche", "État", "Enquêteur", "Détections"]) {
      expect(within(table).getByRole("columnheader", { name: header })).toBeInTheDocument();
    }
    const first = within(table).getByRole("row", { name: /INC-0A1B2C3D/ });
    expect(within(first).getByText("Écart d'intégrité confirmé")).toBeInTheDocument();
    expect(within(first).getByText("Critique")).toBeInTheDocument();
    expect(within(first).getByText("Faux positif")).toBeInTheDocument();
    expect(within(first).getByText("Masquée (aucun accès)")).toBeInTheDocument();
    expect(within(first).getByText("Non attribué")).toBeInTheDocument();
    const second = within(table).getByRole("row", { name: /INC-0A1B2C3E/ });
    expect(within(second).getByText("SomeFutureType")).toBeInTheDocument(); // unknown code: shown as the code
    expect(within(second).getByText("Severe")).toBeInTheDocument();
    expect(within(second).getByText("Non propre à une fiche")).toBeInTheDocument();
    expect(within(second).getByText("Dana Admin")).toBeInTheDocument();
    expect(screen.getByRole("link", { name: "Ouvrir l'incident INC-0A1B2C3D" })).toHaveTextContent("Ouvrir");
  });
});
