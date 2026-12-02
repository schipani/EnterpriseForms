import { resetLanguageSource, setLanguageSource, type Catalog, type Message } from "@enterpriseforms/i18n";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render, screen } from "@testing-library/react";
import type { ReactNode } from "react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { EMPTY_AUDIT_FILTERS, toAuditQuery, validateAuditFilters } from "../components/auditExplorerModel";
import { formatDetail, stateLabel } from "../components/securityCommandTimelineModel";
import { en } from "./en";
import { fr } from "./fr";
import { textIn } from "./index";

/** Phase C14 (AC-C14-01/03/06): the audit feature renders its interface text in French; server text stays marked English. */

const audit = { events: vi.fn(), event: vi.fn(), securityCommands: vi.fn(), mine: vi.fn(), record: vi.fn() };

vi.mock("@enterpriseforms/app-runtime", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@enterpriseforms/app-runtime")>()),
  useApi: () => ({ audit }),
  useSession: () => ({ hasCapability: (capability: string) => capability === "audit.view" }),
}));
vi.mock("@tanstack/react-router", () => ({
  Link: ({ to, children, className, ...rest }: { to: string; children: ReactNode; className?: string; "aria-label"?: string }) => (
    <a href={to} className={className} aria-label={rest["aria-label"]}>
      {children}
    </a>
  ),
  useSearch: () => ({}),
  useParams: () => ({ auditEventId: "0199a2b3-c4d5-7e6f-8123-456789abcdef" }),
}));

const { AuditExplorerPage } = await import("../pages/AuditExplorerPage");
const { AuditEventPage } = await import("../pages/AuditEventPage");
const { SecurityCommandTimelinePage } = await import("../pages/SecurityCommandTimelinePage");
const { ActivityTimeline } = await import("../components/ActivityTimeline");

const ID = "0199a2b3-c4d5-7e6f-8123-456789abcdef";
const SERVER_LABEL = "Future action";
const OTHER_ID = "0199a2b3-c4d5-7e6f-8123-456789abcde1";
const THIRD_ID = "0199a2b3-c4d5-7e6f-8123-456789abcde2";
const SERVER_STATEMENT = "Server ordering sentence.";

function frenchSource(language = "fr-CA") {
  setLanguageSource({ getLanguage: () => language, subscribe: () => () => undefined });
}

function withClient(node: ReactNode) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(<QueryClientProvider client={client}>{node}</QueryClientProvider>);
}

const explorerEvent = {
  auditEventId: ID,
  occurredOn: "2026-11-30T12:00:00Z",
  sequence: 7,
  category: "Record",
  action: "RECORD_VIEWED",
  actionLabel: SERVER_LABEL,
  recognized: true,
  outcome: "Denied",
  actor: { userId: ID, displayName: "Casey Clerk", actorType: "User" },
  target: { entityType: "form_record", entityId: ID },
  formDefinitionId: ID,
  formDisplayName: "Accused",
  formRecordId: ID,
  fieldDefinitionId: null,
  correlationId: ID,
  schemaVersion: 1,
  evidence: "stored",
};
const accessEvidence = { authorityJournalRevision: 42, statement: "Server access sentence." };

/** The longest static fragment (placeholders removed) of each catalog message whose French differs, if long enough to be telling. */
function englishFragments(): string[] {
  const texts = (message: Message) => (typeof message === "string" ? [message] : Object.values(message).filter((v): v is string => typeof v === "string"));
  const french = fr as unknown as Catalog;
  const fragments: string[] = [];
  for (const [key, message] of Object.entries(en as Catalog)) {
    if (JSON.stringify(french[key]) === JSON.stringify(message)) {
      continue;
    }
    for (const text of texts(message)) {
      const longest = text
        .split(/\{[^}]+\}/)
        .map((part) => part.trim())
        .sort((a, b) => b.length - a.length)[0];
      if (longest && longest.length >= 12) {
        fragments.push(longest);
      }
    }
  }
  return fragments;
}

function expectNoEnglishLeak(container: HTMLElement) {
  const attributes = [...container.querySelectorAll("[aria-label],[title],[placeholder]")].flatMap((element) => ["aria-label", "title", "placeholder"].map((name) => element.getAttribute(name) ?? ""));
  const shown = [container.textContent ?? "", ...attributes].join("\n");
  const leaks = englishFragments().filter((fragment) => shown.includes(fragment));
  expect(leaks).toEqual([]);
}

beforeEach(() => {
  vi.clearAllMocks();
  audit.events.mockResolvedValue({ result: { items: [explorerEvent, { ...explorerEvent, auditEventId: OTHER_ID, action: "FUTURE_ACTION", actionLabel: SERVER_LABEL }, { ...explorerEvent, auditEventId: THIRD_ID, action: "FORGED_ACTION", actionLabel: "Unrecognized action", recognized: false }], nextCursor: "next", pageSize: 25, orderingStatement: SERVER_STATEMENT, evidenceStatement: "Server evidence sentence.", accessEvidence } });
  audit.event.mockResolvedValue({
    result: {
      event: explorerEvent,
      description: "Server description sentence.",
      metadata: [{ key: "formDefinitionName", label: "Form", kind: "DirectoryName", value: "Accused" }],
      withheldMetadata: [{ label: "Reason", policy: "Server-only policy sentence." }],
      links: [
        { relation: "record", label: "Open the record (authorized separately)", href: `/app/records/${ID}` },
        { relation: "future", label: "Server-only link", href: "/app/x" },
      ],
      receipt: { state: "None", reason: "AUD-C7-01/G24" },
      orderingStatement: SERVER_STATEMENT,
      evidenceStatement: "Server evidence sentence.",
      accessEvidence,
    },
  });
  audit.securityCommands.mockResolvedValue({
    result: {
      items: [
        {
          source: "Command",
          kind: "CreateShare",
          occurredOn: "2026-11-30T12:00:00Z",
          commandId: ID,
          commandState: "FailedReconciliation",
          committedAuthorizationRevision: 3,
          rejectionCode: null,
          actorUserId: ID,
          actorDisplayName: "Casey Clerk",
          effectiveOn: null,
          evidenceBasis: "CommandRowOnly",
          reportedBy: "BusinessRuntime",
          evidence: { stream: "org", streamRevision: 9, entryDigestHex: "ab", archiveState: "Pending", receiptReferencePresent: false },
          details: [{ key: "plaintext_search_permitted", kind: "Flag", value: "true", values: null, displayName: null }],
          withheldFields: ["reason_note"],
        },
      ],
      nextCursor: null,
      pageSize: 1,
      orderingStatement: SERVER_STATEMENT,
      evidenceStatement: "Server evidence sentence.",
      accessEvidence,
    },
  });
});

afterEach(() => resetLanguageSource());

describe("audit feature interface text", () => {
  it("has a complete French catalog", () => {
    expect(Object.keys(fr).sort()).toEqual(Object.keys(en).sort());
  });

  it("renders the audit explorer in French without English interface text; server text stays marked English; form and actor names are isolated", async () => {
    frenchSource();
    const { container } = withClient(<AuditExplorerPage />);
    expect(await screen.findByRole("heading", { level: 1, name: "Explorateur d'audit" })).toBeInTheDocument();
    expect(await screen.findAllByText("Absent du catalogue")).not.toHaveLength(0);
    expect(screen.getAllByText("Refusé").length).toBeGreaterThan(0);
    expect(screen.getByText(/jusqu'à 25 événements par page/)).toBeInTheDocument();
    expect(screen.getAllByText("Fiche consultée")[0]!.closest("[lang]")).toBeNull();
    const label = screen.getAllByText(SERVER_LABEL)[0]!;
    expect(label.closest("[lang]")?.getAttribute("lang")).toBe("en");
    expect(screen.getAllByText("Action non reconnue").length).toBeGreaterThan(0);
    expect(screen.getByText(SERVER_STATEMENT).closest("[lang]")?.getAttribute("lang")).toBe("en");
    const form = screen.getAllByText("Accused")[0]!;
    expect(form.tagName).toBe("BDI");
    expect(form.getAttribute("dir")).toBe("auto");
    expect(screen.getAllByText("Casey Clerk")[0]!.tagName).toBe("BDI");
    expect(screen.getAllByRole("link", { name: /^Ouvrir l'événement Fiche consultée consigné le / }).length).toBeGreaterThan(0);
    expectNoEnglishLeak(container);
  });

  it("renders an audit event in French; known link relations are translated, unknown ones keep the marked server label", async () => {
    frenchSource();
    audit.event.mockResolvedValueOnce({
      result: {
        event: { ...explorerEvent, action: "FORGED_ACTION", actionLabel: "Unrecognized action", recognized: false },
        description: "Server description sentence.",
        metadata: [{ key: "formDefinitionName", label: "Form", kind: "DirectoryName", value: "Accused" }],
        withheldMetadata: [{ label: "Reason", policy: "Server-only policy sentence." }],
        links: [
          { relation: "record", label: "Open the record (authorized separately)", href: `/app/records/${ID}` },
          { relation: "future", label: "Server-only link", href: "/app/x" },
        ],
        receipt: { state: "None", reason: "AUD-C7-01/G24" },
        orderingStatement: SERVER_STATEMENT,
        evidenceStatement: "Server evidence sentence.",
        accessEvidence,
      },
    });
    const { container } = withClient(<AuditEventPage />);
    expect(await screen.findByText("Action absente du catalogue de caviardage")).toBeInTheDocument();
    expect(screen.getByRole("link", { name: "Ouvrir la fiche (autorisée séparément)" })).toBeInTheDocument();
    expect(screen.getByText("Server-only link").closest("[lang]")?.getAttribute("lang")).toBe("en");
    expect(screen.getByText(/^Aucun reçu d'archive .*\(AUD-C7-01\/G24\)$/)).toBeInTheDocument();
    expect(screen.getByText(/^Cette action ne figure pas dans le catalogue de caviardage/)).toBeInTheDocument();
    expect(screen.queryByText("Server description sentence.")).not.toBeInTheDocument();
    expect(screen.getByRole("heading", { level: 1, name: "Action non reconnue" })).toBeInTheDocument();
    expectNoEnglishLeak(container);
  });

  it("renders a catalogued audit event from the shared audit catalog: name, description, metadata and withheld labels", async () => {
    frenchSource();
    audit.event.mockResolvedValueOnce({
      result: {
        event: { ...explorerEvent, action: "RECORD_ACCESS_GRANTED", actionLabel: "Record shared" },
        description: "A scoped share was committed by the Authority.",
        descriptionSource: "Catalog",
        metadata: [
          { key: "role", label: "Access role", kind: "Code", value: "Reader" },
          { key: "futureKey", label: "Future key", kind: "Count", value: "3" },
        ],
        withheldMetadata: [
          { label: "Field keys", policy: "Field or group key, label or option text — withheld by policy (D8-67a)", key: "fieldKeys", policyCode: "DESIGN_LABEL" },
          { label: "Future withheld", policy: "Server-only policy sentence.", key: "futureWithheld", policyCode: null },
        ],
        links: [],
        receipt: { state: "None", reason: "AUD-C7-01/G24" },
        orderingStatement: SERVER_STATEMENT,
        evidenceStatement: "Server evidence sentence.",
        accessEvidence,
      },
    });
    withClient(<AuditEventPage />);
    expect(await screen.findByRole("heading", { level: 1, name: "Fiche partagée" })).toBeInTheDocument();
    expect(screen.getByText("Un partage limité à des champs a été validé par l'Autorité.")).toBeInTheDocument();
    expect(screen.queryByText("A scoped share was committed by the Authority.")).not.toBeInTheDocument();
    expect(screen.getByText("Rôle d'accès")).toBeInTheDocument();
    expect(screen.getByText("Future key")).toBeInTheDocument();
    expect(screen.getByText("Champs partagés")).toBeInTheDocument();
    expect(screen.getByText(/^Clé, libellé ou texte d'option d'un champ ou d'un groupe/)).toBeInTheDocument();
    expect(screen.getByText("Future withheld").closest("[lang]")?.getAttribute("lang")).toBe("en");
  });

  it("renders the security-command timeline in French from codes", async () => {
    frenchSource("fr");
    const { container } = withClient(<SecurityCommandTimelinePage />);
    expect(await screen.findByText("Créer un partage")).toBeInTheDocument();
    expect(screen.getByText("Échec du rapprochement")).toBeInTheDocument();
    expect(screen.getByText(/^Ligne de la commande seulement/)).toBeInTheDocument();
    expect(screen.getByText("Oui")).toBeInTheDocument();
    expect(screen.getByText(/jusqu'à 1 élément par page/)).toBeInTheDocument();
    expect(screen.getByText("Recherche en texte clair permise").closest("[lang]")).toBeNull();
    expect(screen.getByText("Note sur le motif")).toBeInTheDocument();
    expectNoEnglishLeak(container);
  });

  it("renders record activity in French; the stored description is evidence, unaltered and marked English", () => {
    frenchSource();
    const { container } = render(
      <ActivityTimeline
        events={[{ auditEventId: ID, eventOccurredOn: "2026-11-30T12:00:00Z", eventCategory: "Access", eventAction: "RECORD_ACCESS_GRANTED", eventOutcome: "Success", actorUserId: ID, actorDisplayName: "Casey Clerk", eventDescription: "shared with a team", correlationIdentifier: ID, fileAttachmentId: null, targetEntityId: ID }]}
      />,
    );
    expect(screen.getByText("Réussite")).toBeInTheDocument();
    expect(screen.getByText("Fiche partagée").closest("[lang]")).toBeNull();
    expect(screen.getByText("shared with a team").closest("[lang]")?.getAttribute("lang")).toBe("en");
    expect(screen.getByText("Casey Clerk").tagName).toBe("BDI");
    expectNoEnglishLeak(container);
    render(<ActivityTimeline events={[]} />);
    expect(screen.getByText("Aucune activité enregistrée.")).toBeInTheDocument();
  });

  it("renders audit presentation codes in French: statements, withheld policies, stored evidence, booleans and former members", async () => {
    frenchSource();
    audit.event.mockResolvedValue({
      result: {
        event: { ...explorerEvent, actor: { userId: ID, displayName: "Former member", actorType: "User", displayNameKind: "FormerMember" } },
        description: "stored description as written",
        descriptionSource: "StoredEvidence",
        metadata: [
          { key: "descriptionChanged", label: "Description changed", kind: "Status", value: "Yes", booleanValue: true },
          { key: "plaintextSearchPermitted", label: "Plaintext search permitted", kind: "Status", value: "No", booleanValue: false },
        ],
        withheldMetadata: [
          { label: "Reason", policy: "Free text — withheld by policy (D8-67)", key: "reason", policyCode: "FREE_TEXT" },
          { label: "Field key", policy: "Value not in the expected form — withheld", key: "fieldKey", policyCode: "UNEXPECTED_SHAPE" },
          { label: "Scope", policy: "Server future policy sentence.", key: "scope", policyCode: "SOMETHING_NEW" },
        ],
        links: [],
        receipt: { state: "None", reason: "AUD-C7-01/G24" },
        orderingStatement: SERVER_STATEMENT,
        orderingStatementCode: "AUDIT_EVENT_TIME_ORDER",
        evidenceStatement: "Server evidence sentence.",
        evidenceStatementCode: "AUDIT_BUSINESS_PROJECTION_UNVERIFIED",
        accessEvidence: { ...accessEvidence, statementCode: "AUDIT_ACCESS_AUTHORITY_RECORDED" },
      },
    });
    const { container } = withClient(<AuditEventPage />);
    expect(await screen.findByText(/^Projection de l'application — non vérifiée/)).toBeInTheDocument();
    expect(screen.getByText(/^Du plus récent au plus ancien selon l'heure de l'événement, le numéro de séquence/)).toBeInTheDocument();
    expect(screen.getByText(/^Accès autorisé et consigné par l'Autorité d'autorisation/)).toBeInTheDocument();
    expect(screen.queryByText(SERVER_STATEMENT)).not.toBeInTheDocument();
    expect(screen.queryByText("Server evidence sentence.")).not.toBeInTheDocument();
    expect(screen.getByText(/^Texte libre — non affiché en vertu de la politique/)).toBeInTheDocument();
    expect(screen.getByText(/^Valeur qui n'a pas la forme attendue/)).toBeInTheDocument();
    expect(screen.getByText("Server future policy sentence.").closest("[lang]")?.getAttribute("lang")).toBe("en");
    expect(screen.getByText(/^Description originale enregistrée/)).toBeInTheDocument();
    const stored = screen.getByText("stored description as written");
    expect(stored.tagName).toBe("BDI");
    expect(stored.getAttribute("lang")).toBe("en");
    expect(screen.getByText("Oui")).toBeInTheDocument();
    expect(screen.getByText("Non")).toBeInTheDocument();
    expect(screen.queryByText("Yes")).not.toBeInTheDocument();
    expect(screen.getByText(/Ancien membre/)).toBeInTheDocument();
    expect(screen.queryByText(/Former member/)).not.toBeInTheDocument();
    expectNoEnglishLeak(container);
  });

  it("keeps the server sentence, marked English, for a catalog description and for an absent or unknown statement code", async () => {
    frenchSource();
    audit.event.mockResolvedValue({
      result: {
        event: { ...explorerEvent, action: "FUTURE_ACTION", actionLabel: SERVER_LABEL, actor: { userId: ID, displayName: "Casey Clerk", actorType: "User", displayNameKind: "Directory" } },
        description: "Catalog sentence from the server.",
        descriptionSource: "Catalog",
        metadata: [{ key: "status", label: "Status", kind: "Status", value: "Active" }],
        withheldMetadata: [{ label: "Reason", policy: "Server policy without a code." }],
        links: [],
        receipt: { state: "None", reason: "AUD-C7-01/G24" },
        orderingStatement: SERVER_STATEMENT,
        orderingStatementCode: "SOME_FUTURE_STATEMENT",
        evidenceStatement: "Server evidence sentence.",
        evidenceStatementCode: null,
        accessEvidence,
      },
    });
    withClient(<AuditEventPage />);
    expect((await screen.findByText("Catalog sentence from the server.")).closest("[lang]")?.getAttribute("lang")).toBe("en");
    expect(screen.queryByText(/^Description originale enregistrée/)).not.toBeInTheDocument();
    expect(screen.getByText(SERVER_STATEMENT).closest("[lang]")?.getAttribute("lang")).toBe("en");
    expect(screen.getByText("Server evidence sentence.").closest("[lang]")?.getAttribute("lang")).toBe("en");
    expect(screen.getByText("Server access sentence.").closest("[lang]")?.getAttribute("lang")).toBe("en");
    expect(screen.getByText("Server policy without a code.").closest("[lang]")?.getAttribute("lang")).toBe("en");
    expect(screen.getByText("Active").closest("[lang]")?.getAttribute("lang")).toBe("en");
    const name = screen.getByText("Casey Clerk");
    expect(name.tagName).toBe("BDI");
    expect(name.getAttribute("dir")).toBe("auto");
  });

  it("renders the explorer and timeline ordering statements from their codes, and the former-member actor from the catalog", async () => {
    frenchSource();
    audit.events.mockResolvedValue({
      result: {
        items: [{ ...explorerEvent, actor: { userId: ID, displayName: "Former member", actorType: "User", displayNameKind: "FormerMember" } }],
        nextCursor: null,
        pageSize: 25,
        orderingStatement: SERVER_STATEMENT,
        orderingStatementCode: "AUDIT_EVENT_TIME_ORDER",
        evidenceStatement: "Server evidence sentence.",
        evidenceStatementCode: "AUDIT_BUSINESS_PROJECTION_UNVERIFIED",
        accessEvidence,
      },
    });
    const explorer = withClient(<AuditExplorerPage />);
    expect(await screen.findByText(/^Du plus récent au plus ancien selon l'heure de l'événement, le numéro de séquence/)).toBeInTheDocument();
    expect(screen.getAllByText("Ancien membre").length).toBeGreaterThan(0);
    expect(screen.queryByText(SERVER_STATEMENT)).not.toBeInTheDocument();
    explorer.unmount();

    audit.securityCommands.mockResolvedValue({
      result: { items: [], nextCursor: null, pageSize: 25, orderingStatement: SERVER_STATEMENT, orderingStatementCode: "COMMAND_TIMELINE_EVENT_TIME_ORDER", evidenceStatement: "x", evidenceStatementCode: "COMMAND_TIMELINE_AUTHORITY_ROWS_UNVERIFIED", accessEvidence: { ...accessEvidence, statementCode: "COMMAND_TIMELINE_ACCESS_AUTHORITY_RECORDED" } },
    });
    withClient(<SecurityCommandTimelinePage />);
    expect(await screen.findByText(/^Du plus récent au plus ancien selon l'heure de l'événement.; à heure égale/)).toBeInTheDocument();
    expect(screen.queryByText(SERVER_STATEMENT)).not.toBeInTheDocument();
  });

  it("selects French plural forms (0 and 1 singular) and English plural forms", () => {
    const french = textIn("fr");
    expect(french("audit.explorer.pageStatus", { page: "1", count: 0, revision: "7" })).toContain("jusqu'à 0 événement par page");
    expect(french("audit.explorer.pageStatus", { page: "1", count: 1, revision: "7" })).toContain("jusqu'à 1 événement par page");
    expect(french("audit.timeline.pageStatus", { page: "2", count: 25, revision: "7" })).toContain("jusqu'à 25 éléments par page");
    const english = textIn("en");
    expect(english("audit.explorer.pageStatus", { page: "1", count: 1, revision: "7" })).toContain("up to 1 event per page");
    expect(english("audit.explorer.pageStatus", { page: "1", count: 25, revision: "7" })).toContain("up to 25 events per page");
  });

  it("returns filter validation and model text in the rendered language; the server query does not depend on the language", () => {
    const filters = { ...EMPTY_AUDIT_FILTERS, actorUserId: "alice", action: "record viewed", fromDate: "2026-11-05", toDate: "2026-11-01", category: "Record", outcome: "Denied" };
    const englishQuery = toAuditQuery({ ...filters, actorUserId: ID, action: "RECORD_VIEWED" });
    expect(validateAuditFilters(filters).actorUserId).toBe("Enter a full user identifier.");
    frenchSource();
    expect(validateAuditFilters(filters)).toMatchObject({
      actorUserId: "Entrez un identifiant d'utilisateur complet.",
      action: "Entrez un code d'action, par exemple RECORD_VIEWED.",
      toDate: "La date de fin ne doit pas précéder la date de début.",
    });
    expect(toAuditQuery({ ...filters, actorUserId: ID, action: "RECORD_VIEWED" })).toEqual(englishQuery);
    expect(stateLabel("CommittedAwaitingProjection")).toBe("Validée, en attente de projection");
    expect(stateLabel("SomeFutureState")).toBe("SomeFutureState");
    expect(formatDetail({ key: "recipient", kind: "Principal", value: `team:${ID}`, values: null, displayName: null }).text).toBe("Équipe 0199a2b3…");
    expect(formatDetail({ key: "added_principals", kind: "PrincipalList", value: null, values: [], displayName: null }).text).toBe("aucun");
  });
});
