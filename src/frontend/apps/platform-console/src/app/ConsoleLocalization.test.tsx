import { act, render, screen, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { setCsrfToken } from "../api/client";
import { fr } from "../i18n/fr";
import { CONSOLE_LANGUAGE_CHANNEL, CONSOLE_LANGUAGE_STORAGE_KEY, reloadConsoleLanguageChoice } from "../i18n/language";
import { App } from "./App";

/**
 * Phase C14 AC-C14-21: every Platform Console page renders in French from the Console catalog (smoke), the language switcher
 * changes the language live and for the other Console tabs, `<html lang>` follows, and Console errors render from codes.
 */

const ORG = "01a16640-87f6-7488-a1f1-000000000001";
const REQUEST = "01a194c3-cbb0-70ef-8e74-31d8e5d30001";
const CASE = "01a194c3-cbb0-70ef-8e74-31d8e5d30002";
const OWNER = "01a194d8-0000-7000-8000-000000000001";
const SHA = "a".repeat(16) + "b".repeat(48);
const ISSUER = "https://test-idp.enterpriseforms.invalid";

type Body = Record<string, unknown>;
type Handler = (method: string, path: string) => { status: number; body?: unknown } | undefined;

class FakeBroadcastChannel {
  static open: FakeBroadcastChannel[] = [];
  readonly name: string;
  private readonly listeners = new Set<(event: MessageEvent) => void>();
  constructor(name: string) {
    this.name = name;
    FakeBroadcastChannel.open.push(this);
  }
  addEventListener(_type: "message", listener: (event: MessageEvent) => void) {
    this.listeners.add(listener);
  }
  removeEventListener(_type: "message", listener: (event: MessageEvent) => void) {
    this.listeners.delete(listener);
  }
  postMessage(data: unknown) {
    for (const other of FakeBroadcastChannel.open) {
      if (other !== this && other.name === this.name) for (const listener of other.listeners) listener({ data } as MessageEvent);
    }
  }
  close() {
    FakeBroadcastChannel.open = FakeBroadcastChannel.open.filter((c) => c !== this);
  }
}

const sessionBody = (): Body => ({
  platformOperatorId: "01a194d8-7599-75e4-936d-94caa17075d7",
  displayName: "Morgan Operator (synthetic)",
  issuerUri: "https://platform-operators.dev.enterpriseforms.invalid/",
  subjectIdentifier: "dev-platform-operator-morgan",
  operatorStatus: "Active",
  permissions: [],
  activeOperatorCount: 3,
  authenticationMode: "SyntheticDevelopment",
  evidenceAssurance: "SyntheticDevelopment",
  environmentNotice: "Development operators.",
  csrfToken: "csrf-token-1",
  idleExpiresOn: new Date(Date.now() + 15 * 60_000).toISOString(),
  absoluteExpiresOn: new Date(Date.now() + 120 * 60_000).toISOString(),
});

const requestItem: Body = {
  requestId: REQUEST,
  organizationId: ORG,
  organizationDisplayName: "Northwind Crown Office (synthetic)",
  displayNameHint: "Person 1",
  target: { issuerUri: ISSUER, subjectIdentifier: "person-1" },
  initialRoleName: "Designer",
  requestedByAuthorityUserId: OWNER,
  requestedBy: { issuerUri: ISSUER, subjectIdentifier: "dev-owner" },
  requestedOn: "2026-10-30T12:00:00Z",
  expiresOn: "2099-11-06T12:00:00Z",
  requestState: "Pending",
  approvalStatus: { recorded: 1, required: 2, approvedByMe: false, awaitingOtherOperator: false, pendingApprovalExpiresOn: null },
  availableActions: ["review"],
};
const requestDetail: Body = {
  request: requestItem,
  requestReason: "joins the intake team",
  replacesRequestId: null,
  statementJson: '{"statement_version":2}',
  statementSha256: SHA,
  consequences: ["person-1 (https://test-idp.enterpriseforms.invalid) becomes a member (English).", "A future consequence the Console does not know yet."],
  consequenceItems: [
    { code: "MEMBERSHIP_GRANTED", parameters: { subjectIdentifier: "person-1", issuerUri: ISSUER, organizationDisplayName: "Northwind Crown Office (synthetic)", role: "Designer" } },
    { code: "SOME_FUTURE_CONSEQUENCE", parameters: {} },
  ],
  evidenceAssuranceMode: "SyntheticDevelopment",
  approvals: [],
  myEligibility: { canApprove: false, canReject: true, canWithdraw: false, refusalCode: "OPERATOR_ALREADY_APPROVED", refusalDetail: "english detail" },
  evidenceAssurance: "SyntheticDevelopment (development-only operator keys; not two-human approval evidence)",
  correlationId: "x",
};
const directoryItem: Body = {
  organizationId: ORG,
  organizationDisplayName: "Harbour Legal",
  lifecycle: "Active",
  enabledOwnerCount: 1,
  securityAdministratorCount: 1,
  memberCount: 4,
  needsOwners: true,
  onboardingRequestId: REQUEST,
};
const directoryPage: Body = { items: [directoryItem], totalCount: 1, nextCursor: null, limit: 15, filter: "all", correlationId: "x" };
const directoryDetail: Body = {
  summary: directoryItem,
  authorizationRevision: 7,
  projectionAppliedRevision: 7,
  owners: [{ authorityUserId: OWNER, issuerUri: ISSUER, subjectIdentifier: "owner-old", enabled: false }],
  onboardingApprovedBy: ["Quinn Operator", "Rowan Operator"],
  correlationId: "x",
};
const onboardingItem: Body = {
  requestId: REQUEST,
  organizationId: ORG,
  organizationDisplayName: "Onboard 1",
  ownerCount: 3,
  state: "AwaitingKeyCustody",
  displayState: "AwaitingKeyProvisioning",
  createdOn: "2026-10-30T12:00:00Z",
  expiresOn: "2099-11-06T12:00:00Z",
  approvalsRecorded: 2,
  approvalsRequired: 2,
  approvedByMe: false,
  createdByOperatorDisplayName: "Quinn Operator",
};
const onboardingPage: Body = { items: [onboardingItem], totalCount: 1, nextCursor: null, limit: 15, status: "all", approvedIdentityIssuers: [ISSUER], approvalAssurance: "SyntheticDevelopment", approvalAssuranceMode: "SyntheticDevelopment", correlationId: "x" };
const onboardingDetail: Body = {
  requestId: REQUEST,
  organizationId: ORG,
  organizationDisplayName: "Harbour Legal",
  identityIssuerUri: ISSUER,
  state: "AwaitingKeyCustody",
  displayState: "AwaitingKeyProvisioning",
  justification: "New customer contract signed.",
  createdByPlatformOperatorId: OWNER,
  createdByOperatorDisplayName: "Quinn Operator",
  createdOn: "2026-10-30T12:00:00Z",
  expiresOn: "2099-11-06T12:00:00Z",
  approvedOn: "2026-10-31T12:00:00Z",
  keyCustodyExpiresOn: "2099-11-03T12:00:00Z",
  initializedOn: null,
  closedOn: null,
  closureReason: null,
  closureJustification: null,
  lastInitializationFailureCode: "ORGANIZATION_KEY_NOT_PROVISIONED",
  lastInitializationFailureOn: "2026-10-31T13:00:00Z",
  owners: [{ authorityUserId: OWNER, issuerUri: ISSUER, subjectIdentifier: "owner-a", displayNameHint: "Owner A", verificationMethod: "SupportCallback", verificationReference: "TICKET-1", memberOfOtherOrganizations: true }],
  approvals: [{ approvalId: "01a194d8-0000-7000-8000-0000000000a1", operatorDisplayName: "Quinn Operator", isMine: false, justification: "Checked.", recordedOn: "2026-10-31T12:00:00Z", state: "Withdrawn", closureReason: "WithdrawnByOperator" }],
  approvalsRecorded: 2,
  approvalsRequired: 2,
  statementJson: '{"statement_version":1}',
  statementSha256: SHA,
  keyCustody: { keyName: "org-key-harbour", status: "Invalid", detail: "the key is not an HMAC key", detailCode: "KEY_NOT_HMAC" },
  activation: null,
  myEligibility: {
    canApprove: false,
    canWithdraw: false,
    canReject: false,
    canCancel: true,
    canInitialize: false,
    approveRefusalCode: null,
    approveRefusalDetail: null,
    initializeRefusalCode: "ORGANIZATION_KEY_NOT_PROVISIONED",
    initializeRefusalDetail: "english detail",
  },
  rowRevision: 1,
  approvalAssurance: "SyntheticDevelopment (development-only operator keys)",
  approvalAssuranceMode: "SyntheticDevelopment",
  correlationId: "x",
};
const recoveryItem: Body = {
  caseId: CASE,
  organizationId: ORG,
  organizationDisplayName: "Recover 1",
  incidentReference: "INC-1",
  state: "Open",
  displayState: "WaitingPeriod",
  openedOn: "2026-10-30T12:00:00Z",
  waitingPeriodEndsOn: "2099-11-02T12:00:00Z",
  expiresOn: "2099-11-06T12:00:00Z",
  approvalsRecorded: 3,
  approvalsRequired: 3,
  approvedByMe: true,
  replacementCount: 1,
  openedByOperatorDisplayName: "Quinn Operator",
};
const recoveryPage: Body = { items: [recoveryItem], totalCount: 1, nextCursor: null, limit: 15, status: "all", waitingPeriodSeconds: 20, approvalAssurance: "SyntheticDevelopment", approvalAssuranceMode: "SyntheticDevelopment", correlationId: "x" };
const recoveryDetail: Body = {
  caseId: CASE,
  organizationId: ORG,
  organizationDisplayName: "Harbour Legal",
  state: "Open",
  displayState: "WaitingPeriod",
  incidentReference: "INC-4411",
  justification: "The only owner left the company.",
  openedByPlatformOperatorId: OWNER,
  openedByOperatorDisplayName: "Quinn Operator",
  openedOn: "2026-10-30T12:00:00Z",
  waitingPeriodEndsOn: "2099-11-01T12:00:00Z",
  waitingPeriodRemainingSeconds: 100,
  expiresOn: "2099-11-06T12:00:00Z",
  recoveredOn: null,
  closedOn: null,
  closureReason: null,
  closureJustification: null,
  lastExecutionFailureCode: null,
  lastExecutionFailureOn: null,
  eligibleOwnersBefore: 0,
  eligibleOwnersAfter: 0,
  currentOwners: [{ authorityUserId: OWNER, issuerUri: ISSUER, subjectIdentifier: "owner-old", enabled: true, declaredUnavailable: true, activeSinceCaseOpened: false }],
  subjects: [
    { role: "Replacement", authorityUserId: "01a194d8-0000-7000-8000-000000000009", issuerUri: ISSUER, subjectIdentifier: "owner-new", displayNameHint: "Robin Replacement", isNewIdentity: true, verificationMethod: "SupportCallback", verificationReference: "TICKET-9", unavailabilityReason: null, evidenceReference: null, evidenceSummary: null },
    { role: "DeclaredUnavailable", authorityUserId: OWNER, issuerUri: ISSUER, subjectIdentifier: "owner-old", displayNameHint: "Lee Leaver", isNewIdentity: false, verificationMethod: null, verificationReference: null, unavailabilityReason: "LeftOrganization", evidenceReference: "HR-77", evidenceSummary: "HR confirmed departure." },
  ],
  approvals: [],
  approvalsRecorded: 3,
  approvalsRequired: 3,
  objection: null,
  statementJson: '{"statement_version":1}',
  statementSha256: SHA,
  activation: null,
  myEligibility: { canApprove: false, canWithdraw: false, canCancel: true, canExecute: false, approveRefusalCode: "OPERATOR_ALREADY_APPROVED", approveRefusalDetail: null, executeRefusalCode: "OWNER_RECOVERY_WAITING_PERIOD", executeRefusalDetail: null },
  rowRevision: 1,
  approvalAssurance: "SyntheticDevelopment (development-only operator keys)",
  approvalAssuranceMode: "SyntheticDevelopment",
  correlationId: "x",
};
const memberPage: Body = {
  items: [{ authorityUserId: "01a194d8-0000-7000-8000-000000000020", issuerUri: ISSUER, subjectIdentifier: "member-1", displayName: "Member 1", memberSince: "2026-01-01T00:00:00Z" }],
  totalCount: 1,
  nextCursor: null,
  limit: 10,
  activeOwnerCount: 1,
  maximumOwners: 10,
  correlationId: "x",
};

/** Answers every Console read with the fixtures above; `signedIn` false answers GET /session with SESSION_REQUIRED. */
function installFetch({ signedIn = true, extra }: { signedIn?: boolean; extra?: Handler } = {}) {
  vi.stubGlobal(
    "fetch",
    vi.fn(async (input: string, init?: RequestInit) => {
      const url = new URL(input, "http://127.0.0.1:8095");
      const method = init?.method ?? "GET";
      const path = url.pathname.replace("/console-api/v1", "");
      const answer =
        extra?.(method, path) ??
        (path === "/session"
          ? signedIn
            ? { status: 200, body: sessionBody() }
            : { status: 401, body: { errorCode: "SESSION_REQUIRED", detail: "x" } }
          : path === "/session/development-operators"
            ? { status: 200, body: { operators: [{ subjectIdentifier: "dev-platform-operator-morgan", displayName: "Morgan Operator (synthetic)", issuerUri: "https://x" }], authenticationMode: "English mode", environmentNotice: "English notice", authenticationModeCode: "SyntheticDevelopment", environmentNoticeCode: "DEVELOPMENT_OPERATORS_SYNTHETIC" } }
            : path === "/membership-requests"
              ? { status: 200, body: { items: [requestItem], totalCount: 1, nextCursor: null, limit: 15, status: "needs_decision", journal: {}, evidenceAssurance: "x", correlationId: "x" } }
              : path === `/organizations/${ORG}/membership-requests/${REQUEST}`
                ? { status: 200, body: requestDetail }
                : path === "/organizations"
                  ? { status: 200, body: directoryPage }
                  : path === `/organizations/${ORG}`
                    ? { status: 200, body: directoryDetail }
                    : path === "/organization-onboarding"
                      ? { status: 200, body: onboardingPage }
                      : path === `/organization-onboarding/${REQUEST}`
                        ? { status: 200, body: onboardingDetail }
                        : path === "/owner-recovery"
                          ? { status: 200, body: recoveryPage }
                          : path === `/owner-recovery/${CASE}`
                            ? { status: 200, body: recoveryDetail }
                            : path === `/owner-recovery/organizations/${ORG}/members`
                              ? { status: 200, body: memberPage }
                              : undefined) ?? { status: 404, body: { errorCode: "NOT_FOUND" } };
      return new Response(JSON.stringify(answer.body ?? {}), { status: answer.status, headers: { "Content-Type": "application/json" } });
    }),
  );
}

/** Testing Library normalizes whitespace (including the French non-breaking spaces) in the DOM text; normalize expectations the same way. */
const text = (value: string): string => value.replace(/\s+/g, " ").trim();

function useFrench() {
  window.localStorage.setItem(CONSOLE_LANGUAGE_STORAGE_KEY, "fr");
  reloadConsoleLanguageChoice();
}

beforeEach(() => {
  Element.prototype.hasPointerCapture = () => false;
  Element.prototype.setPointerCapture = () => undefined;
  Element.prototype.releasePointerCapture = () => undefined;
  Element.prototype.scrollIntoView = () => undefined;
  vi.stubGlobal("ResizeObserver", class { observe() {} unobserve() {} disconnect() {} });
  FakeBroadcastChannel.open = [];
  vi.stubGlobal("BroadcastChannel", FakeBroadcastChannel);
  window.localStorage.clear();
  reloadConsoleLanguageChoice();
  setCsrfToken("");
});
afterEach(() => {
  vi.unstubAllGlobals();
  window.localStorage.clear();
  reloadConsoleLanguageChoice();
});

/** Text a French page must not show: English interface prose the catalog replaced (a sample per page plus the shell). */
const ENGLISH_SHELL = ["Sign out", "Operator approvals", "Organizations", "Owner recovery", "Skip to main content"];
function expectFrenchShell() {
  expect(document.documentElement.lang).toBe("fr");
  for (const english of ENGLISH_SHELL) expect(screen.queryByText(english, { exact: true }), english).not.toBeInTheDocument();
  expect(screen.getByRole("navigation", { name: fr["console.shell.navigation"] })).toBeInTheDocument();
  expect(screen.getByRole("button", { name: fr["console.shell.signOut"] })).toBeInTheDocument();
}

describe("French rendering of every Console page (AC-C14-21)", () => {
  it("sign-in: browser fr-CA renders French before sign-in, and the session notice is French", async () => {
    vi.stubGlobal("navigator", { ...navigator, languages: ["fr-CA", "en"], language: "fr-CA" });
    window.history.replaceState(null, "", "/platform/sign-in");
    installFetch({ signedIn: false });
    render(<App />);
    expect(await screen.findByRole("heading", { name: fr["console.signIn.heading"] })).toBeInTheDocument();
    expect(document.documentElement.lang).toBe("fr");
    expect(await screen.findByRole("button", { name: "Se connecter en tant que Morgan Operator (synthetic)" })).toBeInTheDocument();
    expect(screen.getByText(text(fr["console.authenticationMode.SyntheticDevelopment"]))).toBeInTheDocument();
    expect(screen.getByText(text(fr["console.environmentNotice.DEVELOPMENT_OPERATORS_SYNTHETIC"]))).toBeInTheDocument();
    expect(document.title).toBe(`${fr["console.shell.pageTitle.signIn"]} — Console de plateforme`);
  });

  it("operator approvals", async () => {
    useFrench();
    window.history.replaceState(null, "", "/platform/approvals");
    installFetch();
    render(<App />);
    expect(await screen.findByRole("heading", { name: fr["console.approvals.heading"] })).toBeInTheDocument();
    expect(await screen.findByText("Person 1")).toBeInTheDocument();
    expect(screen.getAllByText("Concepteur").length).toBeGreaterThan(0);
    expect(screen.getAllByText("1 sur 2 · en attente d'un autre opérateur").length).toBeGreaterThan(0);
    expect(screen.getAllByRole("button", { name: "Examiner les détails de Person 1 dans Northwind Crown Office (synthetic)" }).length).toBeGreaterThan(0);
    expectFrenchShell();
  });

  it("review request: refusals from codes, Authority English text marked lang=en", async () => {
    useFrench();
    window.history.replaceState(null, "", `/platform/approvals/${ORG}/${REQUEST}`);
    installFetch();
    render(<App />);
    expect(await screen.findByRole("heading", { name: fr["console.review.heading"] })).toBeInTheDocument();
    expect(await screen.findByText("joins the intake team")).toBeInTheDocument();
    // A known consequence code renders in French; an unknown one falls back to its English twin, marked lang="en".
    const granted = text("person-1 (https://test-idp.enterpriseforms.invalid) devient membre de «\u00a0Northwind Crown Office (synthetic)\u00a0» avec le rôle de concepteur.");
    const grantedItem = screen.getByText((_content, element) => element?.tagName === "LI" && text(element.textContent ?? "") === granted);
    // The free-text values are bidi-isolated inside the French sentence.
    expect([...grantedItem.querySelectorAll("bdi[dir=auto]")].map((element) => element.textContent)).toEqual(["person-1", "https://test-idp.enterpriseforms.invalid", "Northwind Crown Office (synthetic)"]);
    expect(screen.queryByText(/becomes a member \(English\)/)).not.toBeInTheDocument();
    const fallback = screen.getByText("A future consequence the Console does not know yet.");
    expect(fallback.closest("[lang]")?.getAttribute("lang")).toBe("en");
    expect(screen.getByText(text(fr["console.assurance.SyntheticDevelopment"]))).toBeInTheDocument();
    expect(screen.getByText(text(`Approuver est indisponible : ${fr["console.error.alreadyApproved.message"]}`))).toBeInTheDocument();
    expect(screen.queryByText(/english detail/)).not.toBeInTheDocument();
    expect(screen.getByRole("button", { name: fr["console.decision.approve"] })).toBeDisabled();
    expectFrenchShell();
  });

  it("organizations and organization details", async () => {
    useFrench();
    window.history.replaceState(null, "", "/platform/organizations");
    installFetch();
    const { unmount } = render(<App />);
    expect(await screen.findByRole("heading", { name: fr["console.organizations.heading"] })).toBeInTheDocument();
    expect(await screen.findByText("Harbour Legal")).toBeInTheDocument();
    expect(screen.getAllByText(fr["console.organizations.fewerThanTwoOwners"]).length).toBeGreaterThan(0);
    expectFrenchShell();
    unmount();

    window.history.replaceState(null, "", `/platform/organizations/${ORG}`);
    render(<App />);
    expect(await screen.findByRole("heading", { name: "Harbour Legal" })).toBeInTheDocument();
    expect(screen.getByText(/approuvée par Quinn Operator et Rowan Operator/)).toBeInTheDocument();
    expect(screen.getByText(fr["console.common.disabled"])).toBeInTheDocument();
    expect(screen.getByText(fr["console.common.technicalDetails"])).toBeInTheDocument();
  });

  it("organization languages card and the permitted-language checklist (BL-LANG-01)", async () => {
    useFrench();
    const view = { organizationId: ORG, defaultLanguageCode: "en", supportedLanguageCodes: ["en", "fr", "es"], permittedLanguageCodes: ["en", "es"], awaitingEnablementLanguageCodes: ["es"], entitlementRevision: 2, isRestricted: true, modifiedOn: null, correlationId: "x" };
    window.history.replaceState(null, "", `/platform/organizations/${ORG}`);
    installFetch({ extra: (_method, path) => (path === `/organizations/${ORG}/language-entitlement` ? { status: 200, body: view } : undefined) });
    const user = userEvent.setup();
    render(<App />);
    const card = (await screen.findByRole("heading", { name: fr["console.languages.title"] })).closest("section") as HTMLElement;
    expect(await within(card).findByText(fr["console.languages.awaiting"])).toBeInTheDocument();
    expect(within(card).getByText(text(fr["console.languages.summary"].replace("{count}", "2").replace("{total}", "3")))).toBeInTheDocument();
    expect(within(card).getByText(fr["console.languages.defaultLanguage"])).toBeInTheDocument();
    await user.click(within(card).getByRole("button", { name: fr["console.languages.edit"] }));
    expect(screen.getByRole("group", { name: fr["console.languages.legend"] })).toBeInTheDocument();
    expect(screen.getByText(text(fr["console.languages.forcedFallback"]))).toBeInTheDocument();
    expect(screen.getByRole("button", { name: fr["console.languages.save"] })).toBeInTheDocument();
    expect(screen.queryByText("Languages available to this organization")).not.toBeInTheDocument();
    expect(screen.queryByText("Edit languages")).not.toBeInTheDocument();
  });

  it("onboarding queue, new organization and onboarding request", async () => {
    useFrench();
    window.history.replaceState(null, "", "/platform/onboarding");
    installFetch();
    const first = render(<App />);
    expect(await screen.findByRole("heading", { name: fr["console.onboarding.heading"] })).toBeInTheDocument();
    expect(await screen.findByText("Onboard 1")).toBeInTheDocument();
    expect(screen.getAllByText(fr["console.state.AwaitingKeyProvisioning"]).length).toBeGreaterThan(0);
    expectFrenchShell();
    first.unmount();

    window.history.replaceState(null, "", "/platform/onboarding/new");
    const second = render(<App />);
    expect(await screen.findByRole("heading", { name: fr["console.onboarding.newOrganization"] })).toBeInTheDocument();
    expect(await screen.findAllByRole("group", { name: /^Propriétaire \d$/ })).toHaveLength(3);
    await userEvent.setup().click(screen.getByRole("button", { name: fr["console.onboardingNew.createRequest"] }));
    expect(await screen.findByText(fr["console.common.fixFields.title"])).toBeInTheDocument();
    second.unmount();

    // A coded dry-run warning renders from the catalog (CheckOutcome is shared by onboarding and recovery).
    const { CheckOutcome } = await import("../pages/OnboardingNewPage");
    const outcome = render(
      <CheckOutcome
        check={{ eligible: true, refusalCode: null, refusalDetail: null, warnings: ["Only 2 initial owners (English)."], warningItems: [{ code: "FEWER_THAN_RECOMMENDED_OWNERS", parameters: { count: 2, recommended: 3 } }] }}
        passedNoWarnings="-"
      />,
    );
    expect(within(outcome.container).getByText(text("Seulement 2 propriétaires initiaux\u00a0: 3 sont recommandés, car avec deux propriétaires, aucun ne pourra ensuite être retiré ni désactivé."))).toBeInTheDocument();
    expect(within(outcome.container).queryByText(/English/)).not.toBeInTheDocument();
    outcome.unmount();

    window.history.replaceState(null, "", `/platform/onboarding/${REQUEST}`);
    render(<App />);
    expect(await screen.findByRole("heading", { name: fr["console.onboardingDetail.heading"] })).toBeInTheDocument();
    expect(await screen.findByRole("list", { name: fr["console.onboardingDetail.progressLabel"] })).toBeInTheDocument();
    expect(screen.getByText(text(fr["console.onboardingDetail.lastFailureTitle"]))).toBeInTheDocument();
    expect(screen.getByText(/Initialiser est indisponible/)).toBeInTheDocument();
    expect(screen.getByText(text(`Motif : ${fr["console.closureReason.WithdrawnByOperator"]}`))).toBeInTheDocument();
    expect(screen.getByText(text("Vérifié par : Rappel par le soutien · référence TICKET-1"))).toBeInTheDocument();
    expect(screen.getByText(text(fr["console.keyCustodyDetail.KEY_NOT_HMAC"]), { exact: false })).toBeInTheDocument();
    expect(screen.queryByText("the key is not an HMAC key")).not.toBeInTheDocument();
  });

  it("owner recovery queue, new recovery case (with the member picker) and recovery case", async () => {
    useFrench();
    window.history.replaceState(null, "", "/platform/recovery");
    installFetch();
    const first = render(<App />);
    expect(await screen.findByRole("heading", { name: fr["console.recovery.heading"] })).toBeInTheDocument();
    expect(await screen.findByText("Recover 1")).toBeInTheDocument();
    expect(screen.getByRole("list", { name: fr["console.recovery.needingTitle"] })).toBeInTheDocument();
    expect(screen.getByText(/1 propriétaire actif · 4 membres/)).toBeInTheDocument();
    expectFrenchShell();
    first.unmount();

    window.history.replaceState(null, "", `/platform/recovery/new?organizationId=${ORG}`);
    const second = render(<App />);
    expect(await screen.findByRole("heading", { name: fr["console.recoveryNew.heading"] })).toBeInTheDocument();
    expect(await screen.findByRole("list", { name: fr["console.recoveryMembers.listLabel"] })).toBeInTheDocument();
    expect(screen.getByText("1 membre actif affiché sur 1.")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Ajouter Member 1" })).toBeInTheDocument();
    expect(screen.getByText("0 sur 3 sélectionnés", { exact: false })).toBeInTheDocument();
    second.unmount();

    window.history.replaceState(null, "", `/platform/recovery/${CASE}`);
    render(<App />);
    expect(await screen.findByRole("heading", { name: fr["console.recoveryDetail.heading"] })).toBeInTheDocument();
    expect(await screen.findByTestId("waiting-remaining")).toHaveTextContent(/restantes/);
    expect(screen.getByText(/Exécuter la récupération est indisponible/)).toBeInTheDocument();
    expect(screen.getByText(`${fr["console.unavailabilityReason.LeftOrganization"]} · preuve HR-77`)).toBeInTheDocument();
    expect(screen.getByText("HR confirmed departure.")).toBeInTheDocument();
  });

  it("page not found", async () => {
    useFrench();
    window.history.replaceState(null, "", "/platform/nowhere");
    installFetch();
    render(<App />);
    expect(await screen.findByRole("heading", { name: fr["console.shell.notFound.heading"] })).toBeInTheDocument();
    expectFrenchShell();
  });
});

describe("Coded-text parameters are plain text", () => {
  const HOSTILE = "<b>x</b><img src=x onerror=alert(1)>";

  for (const language of ["en", "fr"] as const) {
    it(`renders an organization display name with markup literally in a coded consequence (${language})`, async () => {
      window.localStorage.setItem(CONSOLE_LANGUAGE_STORAGE_KEY, language);
      reloadConsoleLanguageChoice();
      window.history.replaceState(null, "", `/platform/approvals/${ORG}/${REQUEST}`);
      const hostileDetail = {
        ...requestDetail,
        consequences: ["English twin"],
        consequenceItems: [{ code: "MEMBERSHIP_GRANTED", parameters: { subjectIdentifier: HOSTILE, issuerUri: HOSTILE, organizationDisplayName: HOSTILE, role: "Designer" } }],
        request: { ...requestItem, organizationDisplayName: HOSTILE },
      };
      installFetch({ extra: (_method, path) => (path === `/organizations/${ORG}/membership-requests/${REQUEST}` ? { status: 200, body: hostileDetail } : undefined) });
      const { container } = render(<App />);
      const consequence = await screen.findByText((_content, element) => element?.tagName === "LI" && (element.textContent ?? "").includes(`(${HOSTILE})`));
      // The hostile values appear literally (three times: subject, issuer, organization) as text, never as markup.
      expect(consequence.textContent!.split(HOSTILE).length - 1).toBe(3);
      expect(consequence.querySelector("b, img")).toBeNull();
      expect(container.querySelector("b, img, [onerror]")).toBeNull();
      expect(consequence.innerHTML).toContain("&lt;b&gt;x&lt;/b&gt;&lt;img src=x onerror=alert(1)&gt;");
    });
  }
});

describe("Console language switching", () => {
  it("switches live from the header, keeps the choice for this browser and updates <html lang> and the title", async () => {
    window.history.replaceState(null, "", "/platform/approvals");
    installFetch();
    render(<App />);
    expect(await screen.findByRole("heading", { name: "Operator approvals" })).toBeInTheDocument();
    expect(document.documentElement.lang).toBe("en");
    const switcher = screen.getByRole("group", { name: "Console language" });
    const french = within(switcher).getByRole("button", { name: "Français" });
    expect(french).toHaveAttribute("lang", "fr");
    expect(within(switcher).getByRole("button", { name: "English" })).toHaveAttribute("aria-pressed", "true");

    await userEvent.setup().click(french);
    expect(await screen.findByRole("heading", { name: fr["console.approvals.heading"] })).toBeInTheDocument();
    expect(document.documentElement.lang).toBe("fr");
    expect(document.title).toBe(`${fr["console.shell.pageTitle.approvals"]} — Console de plateforme`);
    expect(window.localStorage.getItem(CONSOLE_LANGUAGE_STORAGE_KEY)).toBe("fr");
    expect(screen.getByRole("group", { name: fr["console.language.label"] })).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Français" })).toHaveAttribute("aria-pressed", "true");
  });

  it("follows a language change made in another Console tab", async () => {
    window.history.replaceState(null, "", "/platform/approvals");
    installFetch();
    render(<App />);
    expect(await screen.findByRole("heading", { name: "Operator approvals" })).toBeInTheDocument();
    const otherTab = new FakeBroadcastChannel(CONSOLE_LANGUAGE_CHANNEL);
    act(() => otherTab.postMessage("fr"));
    expect(await screen.findByRole("heading", { name: fr["console.approvals.heading"] })).toBeInTheDocument();
    expect(document.documentElement.lang).toBe("fr");
    act(() => otherTab.postMessage("de"));
    expect(screen.getByRole("heading", { name: fr["console.approvals.heading"] })).toBeInTheDocument();
  });

  it("renders a Console error from its code in French after switching, without the server's English detail", async () => {
    window.history.replaceState(null, "", "/platform/approvals");
    installFetch({ extra: (_method, path) => (path === "/membership-requests" ? { status: 503, body: { errorCode: "PLATFORM_JOURNAL_ARCHIVE_PENDING", detail: "archive pending (English diagnostic)", retryable: true } } : undefined) });
    render(<App />);
    expect(await screen.findByText("Temporarily unavailable")).toBeInTheDocument();
    await userEvent.setup().click(screen.getByRole("button", { name: "Français" }));
    expect(await screen.findByText(fr["console.error.journalPending.title"])).toBeInTheDocument();
    expect(screen.getByText(text(fr["console.error.journalPending.message"]), { exact: false })).toBeInTheDocument();
    expect(screen.queryByText(/English diagnostic/)).not.toBeInTheDocument();
    expect(screen.getByRole("button", { name: fr["console.common.tryAgain"] })).toBeInTheDocument();
  });
});
