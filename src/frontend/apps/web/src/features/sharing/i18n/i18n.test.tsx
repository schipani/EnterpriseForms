import { resetLanguageSource, setLanguageSource } from "@enterpriseforms/i18n";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render, screen, within } from "@testing-library/react";
import type { ReactNode } from "react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { en } from "./en";
import { fr } from "./fr";
import { textIn } from "./index";

/**
 * Phase C14 (§3.1, §3.2, AC-C14-01/03): the sharing feature's interface text follows the rendered interface language. French pages
 * show no English catalog text; user data (names, field keys, form names) is shown unchanged; codes are never classified by text.
 */

const recordId = "0199a2b3-c4d5-7e6f-8123-456789abcdef";
const shareId = "0199a2b3-c4d5-7e6f-8123-456789abcd01";

const api = {
  shares: { list: vi.fn(), get: vi.fn(), update: vi.fn(), history: vi.fn(), revoke: vi.fn(), create: vi.fn() },
  audit: { record: vi.fn() },
  accessRequests: { mine: vi.fn(), approvable: vi.fn(), submit: vi.fn(), decline: vi.fn(), cancel: vi.fn(), approve: vi.fn() },
  records: { projection: vi.fn() },
  organization: { users: vi.fn(async () => ({ result: [] })) },
};

vi.mock("@enterpriseforms/app-runtime", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@enterpriseforms/app-runtime")>()),
  useApi: () => api,
  usePresence: () => new Map(),
}));

vi.mock("@tanstack/react-router", () => ({
  Link: ({ children, className, "aria-label": label }: { children: ReactNode; className?: string; "aria-label"?: string }) => (
    <a className={className} aria-label={label}>
      {children}
    </a>
  ),
}));

// Phase C15: the record security card has its own (bilingual) tests.
vi.mock("../components/RecordSecurityCard", () => ({ RecordSecurityCard: () => null }));

// The audit feature renders the timeline rows; here only which events the panel selects matters.
vi.mock("../../audit", () => ({
  ActivityTimeline: ({ events }: { events: readonly { auditEventId: string }[] }) => (
    <ol aria-label="timeline">
      {events.map((event) => (
        <li key={event.auditEventId}>{event.auditEventId}</li>
      ))}
    </ol>
  ),
}));

const { RecordAccessPanel } = await import("../components/RecordAccessPanel");
const { EditShareDialog } = await import("../components/EditShareDialog");
const { AccessRequestsPage } = await import("../pages/AccessRequestsPage");

const french = { getLanguage: () => "fr-CA", subscribe: () => () => undefined };

afterEach(() => {
  resetLanguageSource();
  Object.values(api).forEach((group) => Object.values(group).forEach((fn) => fn.mockReset()));
  api.organization.users.mockImplementation(async () => ({ result: [] }));
});

const renderWith = (node: ReactNode) =>
  render(<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } })}>{node}</QueryClientProvider>);

/** The longest literal fragment (between placeholders) of every English message whose French differs, when it is long enough to be telling. */
function englishFragments(): string[] {
  const fragments = new Set<string>();
  for (const [key, message] of Object.entries(en)) {
    const target = (fr as Record<string, unknown>)[key];
    const texts = typeof message === "string" ? [message] : Object.values(message);
    const targets = typeof target === "string" ? [target] : Object.values(target as Record<string, string>);
    texts.forEach((text, index) => {
      if (text === targets[index]) {
        return;
      }
      const longest = text.split(/\{[A-Za-z_][A-Za-z0-9_]*\}/).sort((a, b) => b.length - a.length)[0]!.trim();
      if (longest.length >= 12) {
        fragments.add(longest);
      }
    });
  }
  return [...fragments];
}

function expectNoEnglish(container: HTMLElement = document.body) {
  const attributes = [...container.querySelectorAll("[aria-label], [title], [placeholder]")].flatMap((element) =>
    ["aria-label", "title", "placeholder"].map((name) => element.getAttribute(name) ?? ""),
  );
  const visible = [container.textContent ?? "", ...attributes].join("\n");
  expect(englishFragments().filter((fragment) => visible.includes(fragment))).toEqual([]);
}

const share = {
  recordShareId: shareId,
  formRecordId: recordId,
  recipientUserId: "user-2",
  recipientTeamId: null,
  recipientDisplayName: "Bob",
  recipientRole: "Contributor",
  fieldKeys: ["given_name"],
  shareStatus: "Active",
  sharedByDisplayName: "Alice",
  shareCreatedOn: "2026-11-26T18:00:00Z",
};

const projection = {
  formRecordId: recordId,
  formDefinitionId: "form-1",
  formDefinitionName: "Inspection record",
  record: { recordId, recordStatus: "Draft", contentRevision: 1, authorizationRevision: 5, committedOperationId: "op-1", integrityStatus: "Verified", values: [{ fieldKey: "given_name", formRecordGroupId: null }], groups: [] },
  fields: [{ fieldKey: "given_name", fieldDisplayName: "Given name" }],
  layoutVersion: { layoutJson: { layoutSchemaVersion: 1, sections: [] } },
  editLayoutVersionId: null,
  permissions: { canRead: true, canEdit: true, canManageAccess: true, canTransferOwnership: true, isCompleteProjection: true, contributorWritesEnabled: true, canEditSharedFields: false },
  lifecycle: { status: "Draft", contentEditable: true },
  relationships: [],
  documents: [],
  sharedFieldAccess: [],
  parentFormRecordId: null,
} as never;

const event = (auditEventId: string, eventAction: string, extra: Record<string, unknown> = {}) => ({
  auditEventId,
  eventOccurredOn: "2026-11-26T18:00:00Z",
  eventCategory: "Record",
  eventAction,
  eventOutcome: "Success",
  actorUserId: null,
  actorDisplayName: null,
  eventDescription: "shared fields changed by a person with shared edit access",
  correlationIdentifier: "c",
  fileAttachmentId: null,
  targetEntityId: null,
  ...extra,
});

describe("sharing catalogs", () => {
  it("French has exactly the English keys", () => {
    expect(Object.keys(fr).sort()).toEqual(Object.keys(en).sort());
    expect(englishFragments().length).toBeGreaterThan(150); // the leak check below is not vacuous
  });

  it("selects plural forms by language (French 0 and 1 are singular)", () => {
    const english = textIn("en");
    const french = textIn("fr");
    expect(english("sharing.reassign.submit", { count: 0 })).toBe("Reassign 0 records");
    expect(english("sharing.reassign.submit", { count: 1 })).toBe("Reassign 1 record");
    expect(english("sharing.reassign.submit", { count: 2 })).toBe("Reassign 2 records");
    expect(french("sharing.reassign.submit", { count: 0 })).toBe("Réattribuer 0 fiche");
    expect(french("sharing.reassign.submit", { count: 1 })).toBe("Réattribuer 1 fiche");
    expect(french("sharing.reassign.submit", { count: 2 })).toBe("Réattribuer 2 fiches");
    expect(english("sharing.edit.unnamedItems", { count: 1 })).toMatch(/^This share also covers 1 earlier value the record/);
    expect(english("sharing.edit.unnamedItems", { count: 3 })).toMatch(/^This share also covers 3 earlier values the record/);
    expect(french("sharing.panel.sharesTitleActive", { count: 1 })).toBe("Partages (1 actif)");
    expect(french("sharing.panel.sharesTitleActive", { count: 2 })).toBe("Partages (2 actifs)");
  });
});

describe("sharing in French", () => {
  it("renders the record Access tab in French; names, field keys and roles from codes; shared edits only by their flag", async () => {
    setLanguageSource(french);
    api.shares.list.mockResolvedValue({ result: { items: [share], authorizationRevision: 5 } });
    api.shares.history.mockResolvedValue({ result: { formRecordId: recordId, truncated: false, authorizationRevision: 5, items: [] } });
    api.audit.record.mockResolvedValue({
      result: {
        events: [
          event("granted", "RECORD_ACCESS_GRANTED"),
          event("flagged-edit", "RECORD_UPDATED", { sharedEdit: true }),
          // The old English description alone never classifies an event as a shared edit (C14 invariant 2).
          event("described-edit", "RECORD_UPDATED"),
          event("viewed", "RECORD_VIEWED"),
        ],
      },
    });
    renderWith(<RecordAccessPanel formRecordId={recordId} projection={projection} />);

    expect(await screen.findByRole("rowheader", { name: "Bob" })).toBeTruthy();
    expect(screen.getByText("Vos autorisations sur cette fiche")).toBeTruthy();
    expect(screen.getByText("Partages (1 actif)")).toBeTruthy();
    expect(screen.getByText("Contributeur")).toBeTruthy();
    expect(screen.getByText("given_name")).toBeTruthy();
    expect(screen.getByRole("button", { name: "Modifier le partage pour : Bob" })).toBeTruthy();
    const timeline = await screen.findByRole("list", { name: "timeline" });
    expect(within(timeline).getAllByRole("listitem").map((item) => item.textContent)).toEqual(["granted", "flagged-edit"]);
    await screen.findByText("Aucune modification de partage ou de propriété pour l'instant.");
    expectNoEnglish();
  });

  it("renders the share edit dialog in French", async () => {
    setLanguageSource(french);
    api.shares.get.mockResolvedValue({
      result: { ...share, fieldValueItemIds: ["i1", "i2"], shareExpiresOn: null, effectiveExpiresOn: null, shareRevision: 4, parentRecordShareId: "p1", delegationDepth: 2, legacyLineageUnresolved: false, invalidationReasonCode: null, grantorUserId: "a", grantorDisplayName: "Alice", authorizationRevision: 5, documents: [] },
    });
    renderWith(<EditShareDialog formRecordId={recordId} share={share as never} projection={projection} onClose={() => undefined} />);

    expect(await screen.findByText("Délégué (niveau 2)")).toBeTruthy();
    expect(screen.getByRole("dialog", { name: "Modifier le partage" })).toBeTruthy();
    expect(screen.getByText(/^Ce partage couvre aussi 1 valeur antérieure/)).toBeTruthy();
    expect(screen.getByRole("button", { name: "Enregistrer le partage" })).toBeTruthy();
    expectNoEnglish();
  });

  it("renders the access requests page in French; reasons and statuses from codes, the form name unchanged and isolated", async () => {
    setLanguageSource(french);
    const row = {
      recordAccessRequestId: "req-1", targetAvailable: true, formRecordId: recordId, formDefinitionName: "Inspection", requestedAccessRole: "Contributor", requestedShareExpiresOn: null,
      requestReasonCode: "EditingRequired", requestStatusName: "Submitted", approvalPending: false, requestRevision: 2, requestSubmittedOn: "2026-11-27T10:00:00Z", requestResolvedOn: null,
      requesterUserId: "u-1", requesterDisplayName: "Riley", fulfillingRecordShareId: null,
    };
    api.accessRequests.mine.mockResolvedValue({ result: { items: [row, { ...row, recordAccessRequestId: "req-2", requestStatusName: "Declined", requestReasonCode: "FutureReasonCode" }], nextCursor: null, incomplete: false } });
    api.accessRequests.approvable.mockResolvedValue({ result: { items: [row], nextCursor: null, incomplete: true } });
    renderWith(<AccessRequestsPage />);

    const pending = await screen.findByRole("table", { name: "Vos demandes d'accès en attente" });
    expect(within(pending).getByText("J'ai besoin de modifier cette fiche")).toBeTruthy();
    expect(within(pending).getByText("En attente d'une décision")).toBeTruthy();
    const formName = within(pending).getByText("Inspection");
    expect(formName.tagName).toBe("BDI");
    expect(formName.getAttribute("dir")).toBe("auto");
    const history = screen.getByRole("table", { name: "Vos demandes d'accès antérieures" });
    expect(within(history).getByText("Refusée")).toBeTruthy();
    expect(screen.getByRole("button", { name: "Approuver la demande de : Riley" })).toBeTruthy();
    expect(screen.getByText(/^Cette liste peut être incomplète/)).toBeTruthy();
    expectNoEnglish();
  });
});
