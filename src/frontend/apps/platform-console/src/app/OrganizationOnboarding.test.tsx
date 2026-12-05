import { render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import type { DirectoryItem, OnboardingDecisionResponse, OnboardingDetail, OnboardingItem } from "../api/client";
import { setCsrfToken } from "../api/client";
import { App } from "./App";

const ORG = "01a16640-87f6-7488-a1f1-000000000001";
const REQUEST = "01a194c3-cbb0-70ef-8e74-31d8e5d30001";
const SHA = "a".repeat(16) + "b".repeat(48);
const ISSUER = "https://test-idp.enterpriseforms.invalid";

interface Call {
  method: string;
  path: string;
  body: Record<string, unknown> | null;
  csrf: string | null;
}
type Handler = (call: Call) => { status: number; body?: unknown } | undefined;

const sessionBody = () => ({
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

function problem(status: number, errorCode: string) {
  return { status, body: { type: "x", title: errorCode, status, detail: "refused", errorCode, retryable: false, correlationId: "01a194c3-cbb0-70ef-8e74-0000000000bb" } };
}

function installFetch(handler: Handler) {
  const calls: Call[] = [];
  vi.stubGlobal(
    "fetch",
    vi.fn(async (input: string, init?: RequestInit) => {
      const url = new URL(input, "http://127.0.0.1:8095");
      const headers = (init?.headers ?? {}) as Record<string, string>;
      const call: Call = {
        method: init?.method ?? "GET",
        path: url.pathname.replace("/console-api/v1", "") + url.search,
        body: init?.body ? (JSON.parse(String(init.body)) as Record<string, unknown>) : null,
        csrf: headers["X-CSRF-Token"] ?? null,
      };
      calls.push(call);
      const answer = (call.path === "/session" ? { status: 200, body: sessionBody() } : handler(call)) ?? { status: 404, body: { errorCode: "NOT_FOUND" } };
      return new Response(JSON.stringify(answer.body ?? {}), { status: answer.status, headers: { "Content-Type": "application/json" } });
    }),
  );
  return calls;
}

const dirItem = (n: number, over: Partial<DirectoryItem> = {}): DirectoryItem => ({
  organizationId: `01a16640-87f6-7488-a1f1-${String(n).padStart(12, "0")}`,
  organizationDisplayName: `Org ${n}`,
  lifecycle: "Active",
  enabledOwnerCount: 3,
  securityAdministratorCount: 1,
  memberCount: 4,
  needsOwners: false,
  onboardingRequestId: null,
  ...over,
});
const dirPage = (items: DirectoryItem[], over: Record<string, unknown> = {}) => ({ items, totalCount: items.length, nextCursor: null, limit: 15, filter: "all", correlationId: "x", ...over });

const queueItem = (n: number, over: Partial<OnboardingItem> = {}): OnboardingItem => ({
  requestId: `01a194c3-cbb0-70ef-8e74-31d8e5d3${String(n).padStart(4, "0")}`,
  organizationId: ORG,
  organizationDisplayName: `Onboard ${n}`,
  ownerCount: 3,
  state: "Pending",
  displayState: "AwaitingApproval",
  createdOn: "2026-10-30T12:00:00Z",
  expiresOn: "2099-11-06T12:00:00Z",
  approvalsRecorded: 0,
  approvalsRequired: 2,
  approvedByMe: false,
  createdByOperatorDisplayName: "Quinn Operator",
  ...over,
});
const queuePage = (items: OnboardingItem[], over: Record<string, unknown> = {}) => ({
  items,
  totalCount: items.length,
  nextCursor: null,
  limit: 15,
  status: "all",
  approvedIdentityIssuers: [ISSUER],
  approvalAssurance: "SyntheticDevelopment",
  approvalAssuranceMode: "SyntheticDevelopment",
  correlationId: "x",
  ...over,
});

const detailOf = (over: Partial<OnboardingDetail> = {}): OnboardingDetail => ({
  requestId: REQUEST,
  organizationId: ORG,
  organizationDisplayName: "Harbour Legal",
  identityIssuerUri: ISSUER,
  state: "Pending",
  displayState: "AwaitingApproval",
  justification: "New customer contract signed.",
  createdByPlatformOperatorId: "01a194d8-7599-75e4-936d-000000000002",
  createdByOperatorDisplayName: "Quinn Operator",
  createdOn: "2026-10-30T12:00:00Z",
  expiresOn: "2099-11-06T12:00:00Z",
  approvedOn: null,
  keyCustodyExpiresOn: null,
  initializedOn: null,
  closedOn: null,
  closureReason: null,
  closureJustification: null,
  lastInitializationFailureCode: null,
  lastInitializationFailureOn: null,
  owners: [
    {
      authorityUserId: "01a194d8-0000-7000-8000-000000000001",
      issuerUri: ISSUER,
      subjectIdentifier: "owner-a",
      displayNameHint: "Owner A",
      verificationMethod: "SupportCallback",
      verificationReference: "TICKET-1",
      memberOfOtherOrganizations: true,
    },
    {
      authorityUserId: "01a194d8-0000-7000-8000-000000000002",
      issuerUri: ISSUER,
      subjectIdentifier: "owner-b",
      displayNameHint: "Owner B",
      verificationMethod: "ContractSignatory",
      verificationReference: "TICKET-2",
      memberOfOtherOrganizations: false,
    },
  ],
  approvals: [],
  approvalsRecorded: 0,
  approvalsRequired: 2,
  statementJson: '{"statement_version":1}',
  statementSha256: SHA,
  keyCustody: { keyName: "org-key-harbour", status: "NotRequired", detail: null },
  activation: null,
  myEligibility: {
    canApprove: true,
    canWithdraw: false,
    canReject: true,
    canCancel: false,
    canInitialize: false,
    approveRefusalCode: null,
    approveRefusalDetail: null,
    initializeRefusalCode: null,
    initializeRefusalDetail: null,
  },
  rowRevision: 1,
  approvalAssurance: "SyntheticDevelopment (development-only operator keys)",
  approvalAssuranceMode: "SyntheticDevelopment",
  correlationId: "01a194c3-cbb0-70ef-8e74-0000000000aa",
  ...over,
});

const decision = (over: Partial<OnboardingDecisionResponse>): OnboardingDecisionResponse => ({
  dryRun: false,
  eligible: true,
  refusalCode: null,
  refusalDetail: null,
  requestId: REQUEST,
  organizationId: ORG,
  decision: "approve",
  statementJson: "{}",
  statementSha256: SHA,
  outcome: "AwaitingSecondApproval",
  approvalsRecorded: 1,
  approvalsRequired: 2,
  state: "Pending",
  displayState: "AwaitingApproval",
  securityCommandId: null,
  archiveState: null,
  replayed: false,
  approvalAssurance: "x",
  approvalAssuranceMode: "SyntheticDevelopment",
  correlationId: "x",
  ...over,
});

beforeEach(() => {
  Element.prototype.hasPointerCapture = () => false;
  Element.prototype.setPointerCapture = () => undefined;
  Element.prototype.releasePointerCapture = () => undefined;
  Element.prototype.scrollIntoView = () => undefined;
  // Radix measures a checkbox inside a form (the permitted-language checklist of the new-organization form).
  vi.stubGlobal("ResizeObserver", class { observe() {} unobserve() {} disconnect() {} });
  setCsrfToken("");
});
afterEach(() => {
  vi.unstubAllGlobals();
});

describe("PG-072 Organizations", () => {
  it("lists organizations with owner coverage, filters to needs owners and pages with the server cursors", async () => {
    window.history.replaceState(null, "", "/platform/organizations");
    const first = Array.from({ length: 15 }, (_, i) => dirItem(i + 1, i === 0 ? { enabledOwnerCount: 1, needsOwners: true } : i === 1 ? { enabledOwnerCount: 2 } : {}));
    const calls = installFetch((c) => {
      if (!c.path.startsWith("/organizations?")) return undefined;
      const params = new URL("http://x" + c.path).searchParams;
      if (params.get("cursor") === "cursor-2") return { status: 200, body: dirPage([dirItem(16), dirItem(17)], { totalCount: 17 }) };
      if (params.get("filter") === "needs_owners") return { status: 200, body: dirPage([dirItem(40, { enabledOwnerCount: 0, needsOwners: true })], { filter: "needs_owners" }) };
      return { status: 200, body: dirPage(first, { totalCount: 17, nextCursor: "cursor-2" }) };
    });
    const user = userEvent.setup();
    render(<App />);
    expect(await screen.findByRole("heading", { name: "Organizations" })).toBeInTheDocument();
    expect(screen.getByText(/no records, documents, teams or shares/)).toBeInTheDocument();
    expect(await screen.findByText("Org 15")).toBeInTheDocument();
    expect(screen.getByText("Fewer than two owners")).toBeInTheDocument();
    expect(screen.getByText("Two owners — three recommended")).toBeInTheDocument();
    expect(screen.getByText(/Showing 1–15 of 17 organizations/)).toBeInTheDocument();
    expect(calls.filter((c) => c.path.startsWith("/organizations?")).every((c) => c.path.includes("limit=15"))).toBe(true);

    await user.click(screen.getByRole("button", { name: "Next" }));
    expect(await screen.findByText("Org 17")).toBeInTheDocument();
    expect(screen.getByText(/Showing 16–17 of 17 organizations/)).toBeInTheDocument();
    await user.click(screen.getByRole("button", { name: "Previous" }));
    expect(await screen.findByText("Org 1")).toBeInTheDocument();

    await user.click(screen.getByRole("combobox", { name: /Show/ }));
    await user.click(await screen.findByRole("option", { name: "Needs owners" }));
    expect(await screen.findByText("Org 40")).toBeInTheDocument();
    expect(calls.some((c) => c.path.includes("filter=needs_owners"))).toBe(true);
  });

  it("shows details with owners, provenance and a technical-details disclosure", async () => {
    const summary = dirItem(7, { onboardingRequestId: REQUEST, enabledOwnerCount: 1, needsOwners: true });
    window.history.replaceState(null, "", `/platform/organizations/${summary.organizationId}`);
    installFetch((c) =>
      c.path === `/organizations/${summary.organizationId}`
        ? {
            status: 200,
            body: {
              summary,
              authorizationRevision: 12,
              projectionAppliedRevision: 12,
              owners: [
                { authorityUserId: "01a194d8-0000-7000-8000-000000000001", issuerUri: ISSUER, subjectIdentifier: "owner-a", enabled: true },
                { authorityUserId: "01a194d8-0000-7000-8000-000000000002", issuerUri: ISSUER, subjectIdentifier: "owner-b", enabled: false },
              ],
              onboardingApprovedBy: ["Quinn Operator", "Rowan Operator"],
              correlationId: "x",
            },
          }
        : undefined,
    );
    render(<App />);
    expect(await screen.findByRole("heading", { name: "Org 7" })).toBeInTheDocument();
    expect(screen.getByText(/Created through Platform Console onboarding, approved by Quinn Operator and Rowan Operator/)).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "View onboarding request" })).toBeInTheDocument();
    expect(screen.getByText("owner-a")).toBeInTheDocument();
    expect(screen.getByText("Disabled")).toBeInTheDocument();
    expect(screen.getByText("Owner recovery is not available yet.")).toBeInTheDocument();
    expect(screen.getByText("Technical details")).toBeInTheDocument();
  });
});

const nm = (english: string, french = english) => ({ english, french });
const defaultsReference = {
  catalogVersion: "2026.11.1",
  tzdbVersion: "2026f",
  combinedDigest: "0".repeat(64),
  countries: [
    { countryCode: "CA", regionId: "region-na", topLevelSortOrder: 1, name: nm("Canada") },
    { countryCode: "MX", regionId: "region-na", topLevelSortOrder: 3, name: nm("Mexico", "Mexique") },
  ],
  regions: [{ regionId: "region-na", regionCode: "NORTH_AMERICA", name: nm("North America", "Amérique du Nord") }],
  languages: [
    { languageCode: "en", nativeName: "English", name: nm("English", "Anglais") },
    { languageCode: "fr", nativeName: "Français", name: nm("French", "Français") },
    { languageCode: "es", nativeName: "Español", name: nm("Spanish", "Espagnol") },
  ],
  datePresets: [
    { presetKey: "iso-24h", localeTag: "en-CA", example: null, name: nm("2026-03-08 24-hour") },
    { presetKey: "mdy-12h", localeTag: "en-US", example: null, name: nm("03/08/2026 12-hour") },
  ],
  numberPresets: [
    { presetKey: "en-ca", localeTag: "en-CA", example: "1,234.56", name: nm("1,234.56 (Canada)") },
    { presetKey: "es-mx", localeTag: "es-MX", example: "1,234.56", name: nm("1,234.56 (Mexico)") },
  ],
  zones: [
    { ianaTimeZoneId: "America/Toronto", name: nm("Eastern Time (Toronto)", "Heure de l'Est (Toronto)") },
    { ianaTimeZoneId: "America/Vancouver", name: nm("Pacific Time (Vancouver)") },
    { ianaTimeZoneId: "America/Mexico_City", name: nm("Central Time (Mexico City)") },
  ],
};
const suggestions: Record<string, unknown> = {
  CA: { countryCode: "CA", regionId: null, ianaTimeZoneId: "America/Toronto", languageCode: "en", dateFormatPresetKey: "iso-24h", numberFormatPresetKey: "en-ca", zoneOrder: [{ ianaTimeZoneId: "America/Toronto", tier: "Country" }, { ianaTimeZoneId: "America/Vancouver", tier: "Country" }, { ianaTimeZoneId: "America/Mexico_City", tier: "Other" }] },
  MX: { countryCode: "MX", regionId: null, ianaTimeZoneId: "America/Mexico_City", languageCode: "es", dateFormatPresetKey: "iso-24h", numberFormatPresetKey: "es-mx", zoneOrder: [{ ianaTimeZoneId: "America/Mexico_City", tier: "Country" }, { ianaTimeZoneId: "America/Toronto", tier: "Other" }] },
};
/** The Console BFF's verified reference snapshot and its proposals (C14b). */
const withDefaults = (inner: Handler): Handler => (c) => {
  if (c.path === "/organization-onboarding/defaults-reference") return { status: 200, body: defaultsReference };
  if (c.path.startsWith("/organization-onboarding/defaults-suggestion?")) return { status: 200, body: suggestions[new URL("http://x" + c.path).searchParams.get("countryCode") ?? ""] };
  return inner(c);
};
const chooseCountry = async (user: ReturnType<typeof userEvent.setup>, name: string) => {
  await user.click(await screen.findByRole("combobox", { name: /^Country/ }, { timeout: 15_000 }));
  await user.click(await screen.findByRole("option", { name }));
  await screen.findByText("Proposed defaults (editable)");
};

describe("PG-073 New organization", () => {
  const fillOwners = async (user: ReturnType<typeof userEvent.setup>, count: number) => {
    for (let n = 1; n <= count; n++) {
      await user.type(screen.getByRole("textbox", { name: new RegExp(`Subject identifier \\(owner ${n}\\)`) }), `subject-${n}`);
      await user.type(screen.getByRole("textbox", { name: new RegExp(`Display name \\(owner ${n}\\)`) }), `Owner ${n}`);
      await user.click(screen.getByRole("combobox", { name: new RegExp(`Verification method \\(owner ${n}\\)`) }));
      await user.click(await screen.findByRole("option", { name: "Support call-back" }));
      await user.type(screen.getByRole("textbox", { name: new RegExp(`Verification reference \\(owner ${n}\\)`) }), `TICKET-${n}`);
    }
  };

  it("requires an explicit country: nothing is sent and the field says so (C14b, AC-C14b-23)", async () => {
    window.history.replaceState(null, "", "/platform/onboarding/new");
    const calls = installFetch(withDefaults((c) => (c.path.startsWith("/organization-onboarding?") ? { status: 200, body: queuePage([]) } : undefined)));
    const user = userEvent.setup();
    render(<App />);
    await screen.findByRole("combobox", { name: /^Country/ }, { timeout: 15_000 });
    expect(screen.queryByText("Proposed defaults (editable)")).not.toBeInTheDocument();
    await user.click(screen.getByRole("button", { name: "Create request" }));
    expect(await screen.findByText("Choose the organization's country.")).toBeInTheDocument();
    expect(calls.some((c) => c.method === "POST")).toBe(false);
  }, 90_000);

  it("proposes Toronto, English and the Canadian presets for Canada, previews them, and every proposal is editable", async () => {
    window.history.replaceState(null, "", "/platform/onboarding/new");
    const calls = installFetch(
      withDefaults((c) => {
        if (c.path.startsWith("/organization-onboarding?")) return { status: 200, body: queuePage([]) };
        if (c.path === "/organization-onboarding" && c.method === "POST") return { status: 200, body: { dryRun: true, eligible: true, refusalCode: null, refusalDetail: null, warnings: [], request: null, replayed: false, correlationId: "x" } };
        return undefined;
      }),
    );
    const user = userEvent.setup();
    const { container } = render(<App />);
    await chooseCountry(user, "Canada");
    expect(screen.getByRole("combobox", { name: /^Time zone/ })).toHaveTextContent("Eastern Time (Toronto)");
    expect(screen.getByRole("combobox", { name: /^Language/ })).toHaveTextContent("English");
    expect(screen.getByRole("combobox", { name: /^Date and time format/ })).toHaveTextContent("2026-03-08 24-hour");
    expect(screen.getByRole("combobox", { name: /^Number format/ })).toHaveTextContent("1,234.56 (Canada)");
    expect(screen.getByText(/Number: -1,234.56/)).toBeInTheDocument();
    expect(screen.getByText(/Date and time \(a sample near a daylight-saving change\)/)).toBeInTheDocument();

    // Every other Canadian zone stays selectable; edit the zone.
    await user.click(screen.getByRole("combobox", { name: /^Time zone/ }));
    await user.click(await screen.findByRole("option", { name: /Pacific Time \(Vancouver\)/ }));
    expect(screen.getByRole("combobox", { name: /^Time zone/ })).toHaveTextContent("Pacific Time (Vancouver)");

    await user.type(screen.getByRole("textbox", { name: /Organization name/ }), "Harbour Legal");
    await fillOwners(user, 3);
    await user.type(screen.getByRole("textbox", { name: /Your justification/ }), "New customer contract signed.");
    await user.click(screen.getByRole("button", { name: "Check" }));
    await screen.findByText("Check passed — nothing was created");
    expect(calls.find((c) => c.method === "POST")!.body!["defaults"]).toMatchObject({ countryCode: "CA", ianaTimeZoneId: "America/Vancouver", languageCode: "en" });

    // A new country discards the edit and proposes afresh (Mexico: Spanish, es-MX number preset).
    await user.click(screen.getByRole("combobox", { name: /^Country/ }));
    await user.click(await screen.findByRole("option", { name: "Mexico" }));
    await waitFor(() => expect(screen.getByRole("combobox", { name: /^Language/ })).toHaveTextContent("Spanish"));
    expect(screen.getByRole("combobox", { name: /^Time zone/ })).toHaveTextContent("Central Time (Mexico City)");
    expect(screen.getByRole("combobox", { name: /^Number format/ })).toHaveTextContent("1,234.56 (Mexico)");

    const axe = (await import("axe-core")).default;
    const result = await axe.run(container, { rules: { "color-contrast": { enabled: false } } });
    expect(result.violations.map((v) => v.id + ": " + v.nodes.map((n) => n.html.slice(0, 80)).join(" | "))).toEqual([]);
  }, 60_000);

  it("offers the permitted-language checklist: every language selected, English and the default forced on, and the explicit list is sent", async () => {
    window.history.replaceState(null, "", "/platform/onboarding/new");
    const calls = installFetch(
      withDefaults((c) => {
        if (c.path.startsWith("/organization-onboarding?")) return { status: 200, body: queuePage([]) };
        if (c.path === "/organization-onboarding" && c.method === "POST") return { status: 200, body: { dryRun: true, eligible: true, refusalCode: null, refusalDetail: null, warnings: [], request: null, replayed: false, correlationId: "x" } };
        return undefined;
      }),
    );
    const user = userEvent.setup();
    render(<App />);
    await chooseCountry(user, "Canada");
    const group = within(screen.getByRole("group", { name: "Languages available to this organization" }));
    for (const name of [/English/, /French/, /Spanish/]) expect(group.getByRole("checkbox", { name })).toBeChecked();
    expect(group.getByRole("checkbox", { name: /English/ })).toBeDisabled();
    expect(group.getByRole("checkbox", { name: /French/ })).toBeEnabled();
    expect(screen.getByText(/Selected languages other than English and the default language start disabled/)).toBeInTheDocument();

    await user.click(group.getByRole("checkbox", { name: /Spanish/ }));
    await user.type(screen.getByRole("textbox", { name: /Organization name/ }), "Harbour Legal");
    await fillOwners(user, 3);
    await user.type(screen.getByRole("textbox", { name: /Your justification/ }), "New customer contract signed.");
    await user.click(screen.getByRole("button", { name: "Check" }));
    await screen.findByText("Check passed — nothing was created");
    expect(calls.find((c) => c.method === "POST")!.body!["defaults"]).toMatchObject({ countryCode: "CA", languageCode: "en", permittedLanguageCodes: ["en", "fr"] });

    // The proposed default of a new country (Mexico: Spanish) is forced on; the operator's other choices stay.
    await user.click(screen.getByRole("combobox", { name: /^Country/ }));
    await user.click(await screen.findByRole("option", { name: "Mexico" }));
    await waitFor(() => expect(screen.getByRole("combobox", { name: /^Language/ })).toHaveTextContent("Spanish"));
    const next = within(screen.getByRole("group", { name: "Languages available to this organization" }));
    expect(next.getByRole("checkbox", { name: /Spanish/ })).toBeChecked();
    expect(next.getByRole("checkbox", { name: /Spanish/ })).toBeDisabled();
    expect(screen.getByText("Always available: this is the organization's default language.")).toBeInTheDocument();
    await user.click(screen.getByRole("button", { name: "Check" }));
    await waitFor(() => expect(calls.filter((c) => c.method === "POST")).toHaveLength(2));
    expect(calls.filter((c) => c.method === "POST")[1]!.body!["defaults"]).toMatchObject({ countryCode: "MX", languageCode: "es", permittedLanguageCodes: ["en", "fr", "es"] });
  }, 90_000);

  it("shows the Authority/Console refusal of invalid defaults as a coded message", async () => {
    window.history.replaceState(null, "", "/platform/onboarding/new");
    installFetch(
      withDefaults((c) => {
        if (c.path.startsWith("/organization-onboarding?")) return { status: 200, body: queuePage([]) };
        if (c.method === "POST") return problem(400, "ORGANIZATION_DEFAULTS_INVALID");
        return undefined;
      }),
    );
    const user = userEvent.setup();
    render(<App />);
    await chooseCountry(user, "Canada");
    await user.type(screen.getByRole("textbox", { name: /Organization name/ }), "Harbour Legal");
    await fillOwners(user, 3);
    await user.type(screen.getByRole("textbox", { name: /Your justification/ }), "New customer contract signed.");
    await user.click(screen.getByRole("button", { name: "Check" }));
    expect(await screen.findByText("The regional defaults are not valid")).toBeInTheDocument();
  }, 60_000);

  it("says onboarding is unavailable and disables the form when no issuer is approved", async () => {
    window.history.replaceState(null, "", "/platform/onboarding/new");
    installFetch((c) => (c.path.startsWith("/organization-onboarding?") ? { status: 200, body: queuePage([], { approvedIdentityIssuers: [] }) } : undefined));
    render(<App />);
    expect(await screen.findByText("Organization onboarding is not available in this environment")).toBeInTheDocument();
    expect(screen.getByRole("textbox", { name: /Organization name/ })).toBeDisabled();
    expect(screen.getByRole("button", { name: "Create request" })).toBeDisabled();
  });

  it("starts with three owners, enforces two as the minimum, validates and shows the three-owner warning", async () => {
    window.history.replaceState(null, "", "/platform/onboarding/new");
    const calls = installFetch(withDefaults((c) => (c.path.startsWith("/organization-onboarding?") ? { status: 200, body: queuePage([]) } : undefined)));
    const user = userEvent.setup();
    render(<App />);
    expect(await screen.findByRole("heading", { name: "New organization" })).toBeInTheDocument();
    await screen.findByRole("textbox", { name: /Organization name/ });
    expect(screen.getAllByRole("group", { name: /^Owner \d$/ })).toHaveLength(3);
    expect(screen.queryByText("Fewer than 3 owners")).not.toBeInTheDocument();
    await user.click(screen.getByRole("button", { name: "Remove owner 3" }));
    expect(screen.getAllByRole("group", { name: /^Owner \d$/ })).toHaveLength(2);
    expect(screen.getByText("Fewer than 3 owners")).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: /^Remove owner/ })).not.toBeInTheDocument(); // two is the minimum

    await chooseCountry(user, "Canada");
    await user.click(screen.getByRole("button", { name: "Create request" }));
    expect(await screen.findByText("Fix the highlighted fields")).toBeInTheDocument();
    expect(screen.getAllByText("Enter the subject identifier.").length).toBe(2);
    expect(calls.some((c) => c.method === "POST")).toBe(false);

    await user.type(screen.getByRole("textbox", { name: /Subject identifier \(owner 1\)/ }), "someone@example.org");
    expect(screen.getByText("Enter the stable subject, never an email address.")).toBeInTheDocument();
  }, 60_000);

  it("checks with a dry run, shows warnings, then creates the request and opens its details", async () => {
    window.history.replaceState(null, "", "/platform/onboarding/new");
    const created = detailOf();
    const calls = installFetch(withDefaults((c) => {
      if (c.path.startsWith("/organization-onboarding?")) return { status: 200, body: queuePage([]) };
      if (c.path === "/organization-onboarding" && c.method === "POST") {
        return c.body?.["dryRun"] === true
          ? {
              status: 200,
              body: { dryRun: true, eligible: true, refusalCode: null, refusalDetail: null, warnings: ["Fewer than three owners were entered."], request: null, replayed: false, correlationId: "x" },
            }
          : { status: 201, body: { dryRun: false, eligible: true, refusalCode: null, refusalDetail: null, warnings: [], request: created, replayed: false, correlationId: "x" } };
      }
      if (c.path === `/organization-onboarding/${REQUEST}`) return { status: 200, body: created };
      return undefined;
    }));
    const user = userEvent.setup();
    render(<App />);
    await screen.findByRole("textbox", { name: /Organization name/ });
    await chooseCountry(user, "Canada");
    await user.click(screen.getByRole("button", { name: "Remove owner 3" }));
    await user.type(screen.getByRole("textbox", { name: /Organization name/ }), "Harbour Legal");
    await fillOwners(user, 2);
    await user.type(screen.getByRole("textbox", { name: /Your justification/ }), "New customer contract signed.");
    await user.click(screen.getByRole("button", { name: "Check" }));
    expect(await screen.findByText("Check passed — nothing was created")).toBeInTheDocument();
    expect(screen.getByText("Fewer than three owners were entered.")).toBeInTheDocument();
    const dry = calls.find((c) => c.method === "POST")!;
    expect(dry.body).toMatchObject({ dryRun: true, organizationDisplayName: "Harbour Legal", justification: "New customer contract signed." });
    expect((dry.body!["initialOwners"] as unknown[]).length).toBe(2);
    expect(dry.body!["defaults"]).toEqual({ countryCode: "CA", regionId: null, ianaTimeZoneId: "America/Toronto", languageCode: "en", dateFormatPresetKey: "iso-24h", numberFormatPresetKey: "en-ca", permittedLanguageCodes: ["en", "fr", "es"] });
    expect(dry.csrf).toBe("csrf-token-1");

    await user.click(screen.getByRole("button", { name: "Create request" }));
    expect(await screen.findByRole("heading", { name: "Onboarding request" })).toBeInTheDocument();
    expect(window.location.pathname).toBe(`/platform/onboarding/${REQUEST}`);
    const posts = calls.filter((c) => c.method === "POST");
    expect(posts[1]!.body).toMatchObject({ dryRun: false });
    expect(String(posts[1]!.body!["idempotencyKey"])).toMatch(/^onb-/);
    expect(posts[1]!.body!["idempotencyKey"]).toBe(posts[0]!.body!["idempotencyKey"]); // unchanged form: same key
  }, 90_000);

  it("shows a dry-run refusal inline", async () => {
    window.history.replaceState(null, "", "/platform/onboarding/new");
    installFetch(withDefaults((c) => {
      if (c.path.startsWith("/organization-onboarding?")) return { status: 200, body: queuePage([]) };
      if (c.method === "POST")
        return {
          status: 200,
          body: { dryRun: true, eligible: false, refusalCode: "ORGANIZATION_NAME_CONFLICT", refusalDetail: null, warnings: [], request: null, replayed: false, correlationId: "x" },
        };
      return undefined;
    }));
    const user = userEvent.setup();
    render(<App />);
    await screen.findByRole("textbox", { name: /Organization name/ });
    await chooseCountry(user, "Canada");
    await user.type(screen.getByRole("textbox", { name: /Organization name/ }), "Harbour Legal");
    await fillOwners(user, 3);
    await user.type(screen.getByRole("textbox", { name: /Your justification/ }), "New customer contract signed.");
    await user.click(screen.getByRole("button", { name: "Check" }));
    expect(await screen.findByText("Organization name already in use")).toBeInTheDocument();
  }, 90_000);
});

describe("PG-074 Onboarding queue", () => {
  it("lists requests with progress chips, filters and pages", async () => {
    window.history.replaceState(null, "", "/platform/onboarding");
    const first = Array.from({ length: 15 }, (_, i) =>
      queueItem(i + 1, i === 0 ? { approvalsRecorded: 1, approvedByMe: true } : i === 1 ? { displayState: "AwaitingKeyProvisioning", state: "AwaitingKeyCustody" } : {}),
    );
    const calls = installFetch((c) => {
      if (!c.path.startsWith("/organization-onboarding?")) return undefined;
      const params = new URL("http://x" + c.path).searchParams;
      if (params.get("cursor") === "c2") return { status: 200, body: queuePage([queueItem(16), queueItem(17)], { totalCount: 17 }) };
      if (params.get("status") === "closed") return { status: 200, body: queuePage([queueItem(50, { displayState: "Rejected", state: "Rejected" })], { status: "closed" }) };
      return { status: 200, body: queuePage(first, { totalCount: 17, nextCursor: "c2" }) };
    });
    const user = userEvent.setup();
    render(<App />);
    expect(await screen.findByText("Onboard 15")).toBeInTheDocument();
    expect(screen.getByText("Approvals 1 of 2 · you approved")).toBeInTheDocument();
    expect(screen.getByText("Awaiting key provisioning")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "New organization" })).toBeInTheDocument();
    expect(screen.getByText(/Showing 1–15 of 17 requests/)).toBeInTheDocument();
    await user.click(screen.getByRole("button", { name: "Next" }));
    expect(await screen.findByText("Onboard 17")).toBeInTheDocument();
    expect(calls.some((c) => c.path.includes("cursor=c2"))).toBe(true);
    await user.click(screen.getByRole("combobox", { name: /Status/ }));
    await user.click(await screen.findByRole("option", { name: "Closed" }));
    expect(await screen.findByText("Onboard 50")).toBeInTheDocument();
    expect(screen.getByText("Rejected")).toBeInTheDocument();
  });
});

describe("PG-074 Onboarding details and decisions", () => {
  const path = `/platform/onboarding/${REQUEST}`;
  function open(detail: OnboardingDetail, extra: Handler = () => undefined) {
    window.history.replaceState(null, "", path);
    return installFetch((c) => (c.method === "GET" && c.path === `/organization-onboarding/${REQUEST}` ? { status: 200, body: detail } : extra(c)));
  }
  const decide = async (user: ReturnType<typeof userEvent.setup>, button: string, confirm: string, text = "Verified with the owner by phone.") => {
    await user.type(await screen.findByRole("textbox", { name: /Your justification/ }), text);
    await user.click(screen.getByRole("button", { name: button }));
    await user.click(await screen.findByRole("checkbox", { name: /I have reviewed/ }));
    await user.click(within(screen.getByRole("dialog")).getByRole("button", { name: confirm }));
  };

  it("shows a pending request with the stepper, owners, fingerprint and an enabled Approve", async () => {
    open(detailOf());
    render(<App />);
    expect(await screen.findByRole("heading", { name: "Onboarding request" })).toBeInTheDocument();
    expect(await screen.findByText("New customer contract signed.")).toBeInTheDocument();
    const stepper = screen.getByRole("list", { name: "Onboarding progress" });
    expect(within(stepper).getByText("Current step")).toBeInTheDocument();
    expect(screen.getByText("Also a member of another organization.")).toBeInTheDocument();
    expect(screen.getByTestId("fingerprint")).toHaveTextContent(SHA.slice(0, 16));
    expect(screen.queryByText("Key custody")).not.toBeInTheDocument();
    await userEvent.setup().type(screen.getByRole("textbox", { name: /Your justification/ }), "Verified with the owner by phone.");
    expect(screen.getByRole("button", { name: "Approve" })).toBeEnabled();
  });

  it("shows the confirmed regional defaults from the signed statement, named from the reference data", async () => {
    const statementJson = JSON.stringify({ statement_version: 1, initial_organization_defaults: { default_country_code: "MX", default_region_id: null, default_iana_time_zone_id: "America/Mexico_City", default_language_code: "es", default_date_format_preset_key: "iso-24h", default_number_format_preset_key: "es-mx" } });
    open(detailOf({ statementJson }), withDefaults(() => undefined));
    render(<App />);
    const card = (await screen.findByRole("heading", { name: "Regional defaults" })).closest("section, div, article") as HTMLElement;
    expect(await within(card.parentElement ?? card).findByText("Mexico (MX)")).toBeInTheDocument();
    expect(within(card.parentElement ?? card).getByText("Central Time (Mexico City) (America/Mexico_City)")).toBeInTheDocument();
    expect(within(card.parentElement ?? card).getByText("Spanish (Español)")).toBeInTheDocument();
    expect(within(card.parentElement ?? card).getByText("2026-03-08 24-hour")).toBeInTheDocument();
    expect(within(card.parentElement ?? card).getByText("1,234.56 (Mexico) — 1,234.56")).toBeInTheDocument();
  });

  it("shows the permitted languages frozen in the statement, or that none restrict the organization", async () => {
    const base = { default_country_code: "MX", default_region_id: null, default_iana_time_zone_id: "America/Mexico_City", default_language_code: "es", default_date_format_preset_key: "iso-24h", default_number_format_preset_key: "es-mx" };
    open(detailOf({ statementJson: JSON.stringify({ statement_version: 1, initial_organization_defaults: { ...base, permitted_language_codes: ["en", "es"] } }) }), withDefaults(() => undefined));
    const { unmount } = render(<App />);
    expect(await screen.findByText("English and Spanish")).toBeInTheDocument();
    expect(screen.getByText("Permitted languages")).toBeInTheDocument();
    unmount();

    open(detailOf({ statementJson: JSON.stringify({ statement_version: 1, initial_organization_defaults: base }) }), withDefaults(() => undefined));
    render(<App />);
    expect(await screen.findByText("All supported languages (no restriction set)")).toBeInTheDocument();
  });

  it("says so when a request carries no regional defaults", async () => {
    open(detailOf());
    render(<App />);
    expect(await screen.findByText("This request carries no regional defaults.")).toBeInTheDocument();
  });

  it("disables Approve for an operator who already approved and says why", async () => {
    open(
      detailOf({
        approvalsRecorded: 1,
        approvals: [
          {
            approvalId: "a1",
            platformOperatorId: "p1",
            operatorDisplayName: "Morgan Operator",
            isMine: true,
            justification: "Checked.",
            recordedOn: "2026-10-30T13:00:00Z",
            state: "Valid",
            closureReason: null,
          },
        ],
        myEligibility: { ...detailOf().myEligibility, canApprove: false, canWithdraw: true, approveRefusalCode: "OPERATOR_ALREADY_APPROVED" },
      }),
    );
    const user = userEvent.setup();
    render(<App />);
    await user.type(await screen.findByRole("textbox", { name: /Your justification/ }), "Changed my mind about this.");
    expect(screen.getByRole("button", { name: "Approve" })).toBeDisabled();
    expect(screen.getByText(/Approve is unavailable: A second approval must come from a different operator/)).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Withdraw my approval" })).toBeEnabled();
    expect(screen.getByText("You")).toBeInTheDocument();
  });

  it("records an approval and reads the request again before it reports success", async () => {
    let reads = 0;
    const calls = open(detailOf(), (c) => (c.path.endsWith("/approvals") ? { status: 200, body: decision({}) } : undefined));
    const base = globalThis.fetch;
    vi.stubGlobal(
      "fetch",
      vi.fn((input: string, init?: RequestInit) => {
        if ((init?.method ?? "GET") === "GET" && String(input).endsWith(REQUEST)) reads++;
        return base(input, init);
      }),
    );
    const user = userEvent.setup();
    render(<App />);
    await decide(user, "Approve", "Record my approval");
    expect(await screen.findByText("Approval recorded — 1 of 2")).toBeInTheDocument();
    const post = calls.find((c) => c.path.endsWith("/approvals"))!;
    expect(post.body).toEqual({ expectedStatementSha256: SHA, justification: "Verified with the owner by phone." });
    expect(post.csrf).toBe("csrf-token-1");
    await waitFor(() => expect(reads).toBe(2));
  });

  it("shows the next step after the second approval", async () => {
    open(detailOf(), (c) =>
      c.path.endsWith("/approvals") ? { status: 200, body: decision({ outcome: "Approved", approvalsRecorded: 2, state: "AwaitingKeyCustody", displayState: "AwaitingKeyProvisioning" }) } : undefined,
    );
    const user = userEvent.setup();
    render(<App />);
    await decide(user, "Approve", "Record my approval", "Second approval after review.");
    expect(await screen.findByText("Request approved — 2 of 2. Next: key provisioning.")).toBeInTheDocument();
  });

  it("refuses a changed request, records nothing and re-reads the current request", async () => {
    let reads = 0;
    window.history.replaceState(null, "", path);
    installFetch((c) => {
      if (c.method === "GET" && c.path === `/organization-onboarding/${REQUEST}`) {
        reads++;
        return { status: 200, body: detailOf({ statementSha256: reads > 1 ? "c".repeat(64) : SHA }) };
      }
      if (c.path.endsWith("/approvals")) return problem(409, "APPROVAL_STATEMENT_CHANGED");
      return undefined;
    });
    const user = userEvent.setup();
    render(<App />);
    await decide(user, "Approve", "Record my approval");
    expect(await screen.findByText("The request changed")).toBeInTheDocument();
    expect(screen.queryByText(/Approval recorded/)).not.toBeInTheDocument();
    await waitFor(() => expect(screen.getByTestId("fingerprint")).toHaveTextContent("c".repeat(16)));
    expect(screen.getAllByRole("button", { name: "Reload request" }).length).toBeGreaterThan(0);
  });

  it("shows the missing key panel with the custody instruction and no Initialize", async () => {
    open(
      detailOf({
        state: "AwaitingKeyCustody",
        displayState: "AwaitingKeyProvisioning",
        approvalsRecorded: 2,
        keyCustody: { keyName: "org-key-harbour", status: "Missing", detail: null },
        myEligibility: { ...detailOf().myEligibility, canApprove: false, canReject: false, canCancel: true, canInitialize: false, initializeRefusalCode: "ORGANIZATION_KEY_NOT_PROVISIONED" },
      }),
    );
    const user = userEvent.setup();
    render(<App />);
    expect(await screen.findByText("org-key-harbour")).toBeInTheDocument();
    expect(screen.getByText(/Waiting for key custody/)).toBeInTheDocument();
    expect(screen.getByText(new RegExp(`onboarding provision-key ${REQUEST}`))).toBeInTheDocument();
    await user.type(screen.getByRole("textbox", { name: /Your justification/ }), "Waiting on the custodian now.");
    expect(screen.getByRole("button", { name: "Initialize organization" })).toBeDisabled();
    expect(screen.getByText(/Initialize is unavailable: Key custody has not provisioned/)).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Cancel request" })).toBeEnabled();
  });

  it("initializes a ready organization and reports activating only from the confirmed response", async () => {
    const ready = detailOf({
      state: "AwaitingKeyCustody",
      displayState: "AwaitingKeyProvisioning",
      approvalsRecorded: 2,
      keyCustody: { keyName: "org-key-harbour", status: "Ready", detail: null },
      myEligibility: { ...detailOf().myEligibility, canApprove: false, canReject: false, canCancel: true, canInitialize: true },
    });
    const activating = detailOf({
      state: "Initialized",
      displayState: "Activating",
      approvalsRecorded: 2,
      keyCustody: ready.keyCustody,
      activation: { status: "Activating", authorizationRevision: 5, projectionAppliedRevision: 4 },
      myEligibility: { ...ready.myEligibility, canCancel: false, canInitialize: false },
    });
    let reads = 0;
    window.history.replaceState(null, "", path);
    const calls = installFetch((c) => {
      if (c.method === "GET" && c.path === `/organization-onboarding/${REQUEST}`) {
        reads++;
        return { status: 200, body: reads > 1 ? activating : ready };
      }
      if (c.path.endsWith("/initialize")) return { status: 200, body: decision({ outcome: "Initialized", decision: "initialize", state: "Initialized", displayState: "Activating" }) };
      return undefined;
    });
    const user = userEvent.setup();
    render(<App />);
    expect(await screen.findByText("Key ready — the organization can be initialized.")).toBeInTheDocument();
    await decide(user, "Initialize organization", "Initialize organization", "Key verified, initializing now.");
    expect(await screen.findByText("Organization initialized — activating")).toBeInTheDocument();
    expect(calls.find((c) => c.path.endsWith("/initialize"))?.body).toEqual({ expectedStatementSha256: SHA, justification: "Key verified, initializing now." });
    expect(await screen.findByText(/The organization is activating/)).toBeInTheDocument();
    expect(screen.getAllByRole("button", { name: "Refresh" }).length).toBeGreaterThan(0);
  });

  it("explains a key that is not provisioned when initialization is refused by the Authority", async () => {
    const ready = detailOf({
      state: "AwaitingKeyCustody",
      displayState: "AwaitingKeyProvisioning",
      approvalsRecorded: 2,
      keyCustody: { keyName: "k", status: "Ready", detail: null },
      myEligibility: { ...detailOf().myEligibility, canApprove: false, canReject: false, canCancel: true, canInitialize: true },
    });
    open(ready, (c) => (c.path.endsWith("/initialize") ? problem(409, "ORGANIZATION_KEY_NOT_PROVISIONED") : undefined));
    const user = userEvent.setup();
    render(<App />);
    await decide(user, "Initialize organization", "Initialize organization", "Key verified, initializing now.");
    expect(await screen.findByText("The organization key is not provisioned yet")).toBeInTheDocument();
    expect(screen.queryByText(/initialized — activating/)).not.toBeInTheDocument();
  });

  it("shows an active organization", async () => {
    open(
      detailOf({
        state: "Initialized",
        displayState: "Active",
        approvalsRecorded: 2,
        activation: { status: "Active", authorizationRevision: 5, projectionAppliedRevision: 5 },
        myEligibility: { ...detailOf().myEligibility, canApprove: false, canReject: false },
      }),
    );
    render(<App />);
    expect(await screen.findByText("The organization is active.")).toBeInTheDocument();
    expect(screen.getByText(/No decision is available for this request/)).toBeInTheDocument();
  });
});

const entitlementView = (over: Record<string, unknown> = {}) => ({
  organizationId: ORG,
  defaultLanguageCode: "en",
  supportedLanguageCodes: ["en", "fr", "es"],
  permittedLanguageCodes: ["en", "fr", "es"],
  awaitingEnablementLanguageCodes: [],
  entitlementRevision: 0,
  isRestricted: false,
  modifiedOn: null,
  correlationId: "x",
  ...over,
});

describe("BL-LANG-01 organization languages card (PG-072 details)", () => {
  const summary = dirItem(1, { organizationId: ORG });
  const detailBody = { summary, authorizationRevision: 12, projectionAppliedRevision: 12, owners: [], onboardingApprovedBy: [], correlationId: "x" };
  const open = (entitlement: () => { status: number; body?: unknown }, extra: Handler = () => undefined) => {
    window.history.replaceState(null, "", `/platform/organizations/${ORG}`);
    return installFetch(
      withDefaults((c) => {
        if (c.method === "GET" && c.path === `/organizations/${ORG}`) return { status: 200, body: detailBody };
        if (c.path === `/organizations/${ORG}/language-entitlement`) return extra(c) ?? entitlement();
        return undefined;
      }),
    );
  };
  const card = async () => (await screen.findByRole("heading", { name: "Languages" })).closest("section") as HTMLElement;

  it("says an organization without an entitlement row is unrestricted", async () => {
    open(() => ({ status: 200, body: entitlementView() }));
    render(<App />);
    expect(await within(await card()).findByText("All supported languages (no restriction set)")).toBeInTheDocument();
    expect(within(await card()).getByRole("button", { name: "Edit languages" })).toBeEnabled();
  });

  it("lists the permitted languages, marks those awaiting the organization's enablement and the default language", async () => {
    open(() => ({ status: 200, body: entitlementView({ isRestricted: true, entitlementRevision: 3, permittedLanguageCodes: ["en", "es"], awaitingEnablementLanguageCodes: ["es"] }) }));
    render(<App />);
    const languages = within(await within(await card()).findByRole("list", { name: "Permitted languages" }));
    expect(languages.getAllByRole("listitem")).toHaveLength(2);
    expect(languages.getByText("Spanish")).toBeInTheDocument();
    expect(languages.getByText("Awaiting enablement by the organization")).toBeInTheDocument();
    expect(languages.getByText("Default language")).toBeInTheDocument();
    expect(within(await card()).getByText("Permitted languages for this organization: 2 of 3 supported languages.")).toBeInTheDocument();
  });

  it("edits with the shared checklist: English and the default stay on, a justification is required, and the saved set replaces the card", async () => {
    const calls = open(() => ({ status: 200, body: entitlementView() }), (c) =>
      c.method === "PUT" ? { status: 200, body: entitlementView({ isRestricted: true, entitlementRevision: 1, permittedLanguageCodes: ["en", "fr"], awaitingEnablementLanguageCodes: [] }) } : undefined,
    );
    const user = userEvent.setup();
    render(<App />);
    await user.click(await within(await card()).findByRole("button", { name: "Edit languages" }));
    const group = within(screen.getByRole("group", { name: "Languages available to this organization" }));
    expect(group.getByRole("checkbox", { name: /English/ })).toBeChecked();
    expect(group.getByRole("checkbox", { name: /English/ })).toBeDisabled();
    expect(screen.getByText("Always available: English is the fallback language.")).toBeInTheDocument();
    expect(screen.getByText("Change at least one language to save.")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Save languages" })).toBeDisabled();

    await user.click(group.getByRole("checkbox", { name: /Spanish/ }));
    expect(group.getByRole("checkbox", { name: /Spanish/ })).not.toBeChecked();
    await user.click(screen.getByRole("button", { name: "Save languages" }));
    expect(await screen.findByText("Enter 1 to 500 characters.")).toBeInTheDocument();
    expect(calls.some((c) => c.method === "PUT")).toBe(false);

    await user.type(screen.getByRole("textbox", { name: /Your justification/ }), "The contract covers English and French.");
    await user.click(screen.getByRole("button", { name: "Save languages" }));
    expect(await screen.findByText("Languages saved")).toBeInTheDocument();
    const put = calls.find((c) => c.method === "PUT")!;
    expect(put.csrf).toBe("csrf-token-1");
    expect(put.body).toEqual({ permittedLanguageCodes: ["en", "fr"], expectedEntitlementRevision: 0, justification: "The contract covers English and French." });
    expect(within(await card()).getByRole("list", { name: "Permitted languages" })).toBeInTheDocument();
    expect(within(await card()).queryByRole("group")).not.toBeInTheDocument();
  });

  it("forces a non-English default language on and cannot clear it", async () => {
    open(() => ({ status: 200, body: entitlementView({ defaultLanguageCode: "fr", isRestricted: true, entitlementRevision: 1, permittedLanguageCodes: ["en", "fr"] }) }));
    const user = userEvent.setup();
    render(<App />);
    await user.click(await within(await card()).findByRole("button", { name: "Edit languages" }));
    const french = screen.getByRole("checkbox", { name: /French/ });
    expect(french).toBeChecked();
    expect(french).toBeDisabled();
    expect(screen.getByText("Always available: this is the organization's default language.")).toBeInTheDocument();
  });

  it("explains a stale revision, offers a reload and saves nothing", async () => {
    let current = entitlementView();
    open(() => ({ status: 200, body: current }), (c) => (c.method === "PUT" ? problem(409, "LANGUAGE_ENTITLEMENT_REVISION_STALE") : undefined));
    const user = userEvent.setup();
    render(<App />);
    await user.click(await within(await card()).findByRole("button", { name: "Edit languages" }));
    await user.click(screen.getByRole("checkbox", { name: /Spanish/ }));
    await user.type(screen.getByRole("textbox", { name: /Your justification/ }), "Contract change.");
    await user.click(screen.getByRole("button", { name: "Save languages" }));
    expect(await screen.findByText("The languages changed")).toBeInTheDocument();
    current = entitlementView({ isRestricted: true, entitlementRevision: 2, permittedLanguageCodes: ["en"] });
    await user.click(screen.getByRole("button", { name: "Reload languages" }));
    expect(await within(await card()).findByText("Permitted languages for this organization: 1 of 3 supported languages.")).toBeInTheDocument();
  });

  it("shows the Authority's refusals of an invalid set or a withdrawn default language by their codes", async () => {
    open(() => ({ status: 200, body: entitlementView() }), (c) => (c.method === "PUT" ? problem(422, "LANGUAGE_ENTITLEMENT_DEFAULT_REQUIRED") : undefined));
    const user = userEvent.setup();
    render(<App />);
    await user.click(await within(await card()).findByRole("button", { name: "Edit languages" }));
    await user.click(screen.getByRole("checkbox", { name: /Spanish/ }));
    await user.type(screen.getByRole("textbox", { name: /Your justification/ }), "Contract change.");
    await user.click(screen.getByRole("button", { name: "Save languages" }));
    expect(await screen.findByText("The default language cannot be withdrawn")).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Reload languages" })).not.toBeInTheDocument();
  });
});

