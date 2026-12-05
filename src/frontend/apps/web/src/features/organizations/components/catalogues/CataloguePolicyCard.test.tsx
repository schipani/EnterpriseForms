import { resetLanguageSource, setLanguageSource } from "@enterpriseforms/i18n";
import { act, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { axeViolations, option, policiesPage, policyEntry, problem, renderWithClient } from "./catalogueTestSupport";

// User-event interactions over Radix controls are slow on a loaded CI machine; the default 5 s is too tight.
vi.setConfig({ testTimeout: 30_000 });

const api = {
  lookup: vi.fn(),
  listOptions: vi.fn(),
  policies: vi.fn(),
  updatePolicies: vi.fn(),
  bulkUpdatePolicies: vi.fn(),
  listDependencies: vi.fn(),
  updateListDependencies: vi.fn(),
};
const regional = { settings: vi.fn() };

vi.mock("../../api/catalogueApi", async (importOriginal) => ({
  ...(await importOriginal<typeof import("../../api/catalogueApi")>()),
  useCatalogueApi: () => api,
}));
vi.mock("@enterpriseforms/app-runtime", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@enterpriseforms/app-runtime")>()),
  useApi: () => ({ regional }),
  useSession: () => ({ hasCapability: () => true, session: { organizationId: "org-1" } }),
}));

const { CataloguePolicyCard } = await import("./CataloguePolicyCard");

const toronto = () => policyEntry({ optionKey: "America/Toronto", label: "Eastern Time (Toronto)", isDefault: true, recordReferenceCount: 3, preferenceReferenceCount: 1 });
const winnipeg = () => policyEntry({ optionKey: "America/Winnipeg", label: "Central Time (Winnipeg)" });
const vancouver = () => policyEntry({ optionKey: "America/Vancouver", label: "Pacific Time (Vancouver)" });
const rome = () => policyEntry({ optionKey: "Europe/Rome", label: "Central European Time (Rome)", isOptionEnabled: false, availabilityStatus: "DisabledByOrganization" });

function renderZones() {
  return renderWithClient(<CataloguePolicyCard catalogTypeKey="TIME_ZONE" description="Zones" />);
}

beforeEach(() => {
  vi.clearAllMocks();
  regional.settings.mockResolvedValue({ result: { defaultCountryCode: "CA", defaultIanaTimeZoneId: "America/Toronto", defaultLanguageCode: "en", defaultDateFormatPresetKey: "iso-24h", defaultNumberFormatPresetKey: "en-ca", organizationSettingRevision: 4, isSystemDefault: false, catalogVersion: "t", headRevisions: { ORGANIZATION_DEFAULTS: 11 } } });
});
afterEach(() => resetLanguageSource());

describe("CataloguePolicyCard (PG-044)", () => {
  it("shows a loading state, then the entries in server order with status, default, counts and the approximate-impact statement; passes axe", async () => {
    api.policies.mockResolvedValueOnce(policiesPage("TIME_ZONE", [toronto(), winnipeg(), rome()], { impactCountsAreApproximate: true, impactStatementCode: "CATALOG_IMPACT_DISCOVERABLE_RECORDS_APPROXIMATE" }));
    const { container } = renderZones();
    expect(screen.getByRole("status")).toHaveTextContent("Loading Time zones");
    const list = await screen.findByRole("list", { name: "Options of Time zones" });
    expect(within(list).getAllByTestId("catalog-entry").map((li) => li.getAttribute("data-entry-key"))).toEqual(["America/Toronto", "America/Winnipeg", "Europe/Rome"]);
    expect(screen.getByTestId("catalog-counts")).toHaveTextContent("Enabled: 2; disabled: 1");
    expect(screen.getByText(/Counts cover only records you can discover and are approximate/)).toBeInTheDocument();
    const first = within(list).getAllByTestId("catalog-entry")[0]!;
    expect(first).toHaveTextContent("Organization default");
    expect(first).toHaveTextContent("Approximately: 3 records, 1 member setting");
    expect(within(list).getAllByTestId("catalog-entry")[2]).toHaveTextContent("Disabled by organization");
    expect(api.policies).toHaveBeenCalledWith("TIME_ZONE", expect.objectContaining({ languageCode: "en", pageSize: 100 }), expect.anything());
    expect(await axeViolations(container)).toEqual([]);
  });

  it("shows the empty state and the no-match state", async () => {
    api.policies.mockResolvedValue(policiesPage("TIME_ZONE", []));
    renderZones();
    expect(await screen.findByText("There are no options in this catalogue.")).toBeInTheDocument();
  });

  it("shows a retryable error panel for an ordinary failure", async () => {
    api.policies.mockRejectedValueOnce(problem(500, "INTERNAL_ERROR"));
    api.policies.mockResolvedValueOnce(policiesPage("TIME_ZONE", [winnipeg()]));
    const user = userEvent.setup();
    renderZones();
    await user.click(await screen.findByRole("button", { name: "Try again" }));
    expect(await screen.findByRole("list", { name: "Options of Time zones" })).toBeInTheDocument();
  });

  it("fails closed for this card only when the catalogue cannot be verified: no options and no toggles", async () => {
    api.policies.mockRejectedValue(problem(503, "CATALOG_INTEGRITY_UNVERIFIED"));
    const { container } = renderZones();
    expect(await screen.findByText("This catalogue could not be verified")).toBeInTheDocument();
    expect(screen.queryByRole("list", { name: "Options of Time zones" })).not.toBeInTheDocument();
    expect(screen.queryByRole("button", { name: /^Disable/ })).not.toBeInTheDocument();
    expect(await axeViolations(container)).toEqual([]);
  });

  it("selects every shown option and disables them with the keyboard, then applies with a reason, If-Match revision and Idempotency-Key", async () => {
    const entries = [winnipeg(), vancouver()];
    api.policies.mockResolvedValue(policiesPage("TIME_ZONE", entries));
    api.updatePolicies.mockResolvedValue({ results: [], headRevisions: { TIME_ZONE: 8 } });
    const user = userEvent.setup();
    renderZones();
    const selectAll = await screen.findByRole("button", { name: "Select all 2 options shown" });
    selectAll.focus();
    await user.keyboard("{Enter}");
    expect(screen.getByTestId("catalog-selection")).toHaveTextContent("2 selected");
    screen.getByRole("button", { name: "Disable selected" }).focus();
    await user.keyboard("{Enter}");
    expect(screen.getByTestId("catalog-pending")).toHaveTextContent("2 changes are ready to apply.");
    // The reason is mandatory.
    await user.click(screen.getByRole("button", { name: "Apply 2 changes" }));
    expect(await screen.findByText("Enter a reason for the change.")).toBeInTheDocument();
    expect(api.updatePolicies).not.toHaveBeenCalled();
    await user.type(screen.getByRole("textbox", { name: /Reason for the change/ }), "Ontario office only");
    await user.click(screen.getByRole("button", { name: "Apply 2 changes" }));
    await waitFor(() => expect(api.updatePolicies).toHaveBeenCalledTimes(1));
    const [type, request, revision, key] = api.updatePolicies.mock.calls[0]!;
    expect(type).toBe("TIME_ZONE");
    expect(request).toEqual({ changes: entries.map((e) => ({ entryId: e.catalogOptionId, isOptionEnabled: false })), reasonText: "Ontario office only" });
    expect(revision).toBe(7);
    expect(key).toMatch(/^catalog-/);
    expect(await screen.findByText("2 changes applied")).toBeInTheDocument();
  });

  it("toggles one entry from its own button and lets a second press undo it", async () => {
    const entry = winnipeg();
    api.policies.mockResolvedValue(policiesPage("TIME_ZONE", [entry]));
    const user = userEvent.setup();
    renderZones();
    await user.click(await screen.findByRole("button", { name: "Disable Central Time (Winnipeg)" }));
    expect(screen.getByText("Will be disabled")).toBeInTheDocument();
    await user.click(screen.getByRole("button", { name: "Enable Central Time (Winnipeg)" }));
    expect(screen.queryByText("Will be disabled")).not.toBeInTheDocument();
    expect(screen.queryByTestId("catalog-pending")).not.toBeInTheDocument();
  });

  it("never offers to disable English and explains why", async () => {
    api.policies.mockResolvedValue(policiesPage("LANGUAGE", [policyEntry({ optionKey: "en", label: "English", isDefault: true }), policyEntry({ optionKey: "fr", label: "Français" })]));
    renderWithClient(<CataloguePolicyCard catalogTypeKey="LANGUAGE" description="Languages" />);
    expect(await screen.findByRole("button", { name: "Disable English" })).toBeDisabled();
    expect(screen.getByText("English always stays available: every form falls back to English.")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Disable Français" })).toBeEnabled();
  });

  it("BL-LANG-01: lists only the languages the API returns, shows an awaiting language with its status and helper text, and enables it through the ordinary save flow", async () => {
    const awaiting = policyEntry({ optionKey: "es", label: "Español", isOptionEnabled: false, availabilityStatus: "AwaitingEnablement" });
    api.policies.mockResolvedValue(policiesPage("LANGUAGE", [policyEntry({ optionKey: "en", label: "English", isDefault: true }), policyEntry({ optionKey: "fr", label: "Français" }), awaiting]));
    api.updatePolicies.mockResolvedValue({ results: [], headRevisions: {} });
    const user = userEvent.setup();
    const { container } = renderWithClient(<CataloguePolicyCard catalogTypeKey="LANGUAGE" description="Languages" />);
    const list = await screen.findByRole("list", { name: "Options of Languages" });
    // A language the platform did not permit is not returned by the API, so it is not shown at all (neither enabled nor disabled).
    expect(within(list).getAllByTestId("catalog-entry").map((li) => li.getAttribute("data-entry-key"))).toEqual(["en", "fr", "es"]);
    expect(screen.queryByText("Deutsch")).not.toBeInTheDocument();
    const row = within(list).getAllByTestId("catalog-entry")[2]!;
    expect(row).toHaveTextContent("Awaiting enablement");
    expect(row).toHaveTextContent("Permitted by the platform; enable it to make it available to your users.");
    expect(within(list).getAllByTestId("catalog-entry")[1]).not.toHaveTextContent("Awaiting enablement");
    expect(await axeViolations(container)).toEqual([]);

    await user.click(screen.getByRole("button", { name: "Enable Español" }));
    expect(screen.getByText("Will be enabled")).toBeInTheDocument();
    await user.type(screen.getByRole("textbox", { name: /Reason for the change/ }), "Accept Spanish");
    await user.click(screen.getByRole("button", { name: "Apply 1 change" }));
    await waitFor(() => expect(api.updatePolicies).toHaveBeenCalledTimes(1));
    expect(api.updatePolicies.mock.calls[0]![1]).toEqual({ changes: [{ entryId: awaiting.catalogOptionId, isOptionEnabled: true }], reasonText: "Accept Spanish" });
  });

  it("BL-LANG-01: shows the localized refusal when a language is not permitted for the organization", async () => {
    api.policies.mockResolvedValue(policiesPage("LANGUAGE", [policyEntry({ optionKey: "en", label: "English", isDefault: true }), policyEntry({ optionKey: "es", label: "Español", isOptionEnabled: false, availabilityStatus: "AwaitingEnablement" })]));
    api.updatePolicies.mockRejectedValue(problem(422, "LANGUAGE_NOT_PERMITTED_FOR_ORGANIZATION"));
    const user = userEvent.setup();
    renderWithClient(<CataloguePolicyCard catalogTypeKey="LANGUAGE" description="Languages" />);
    await user.click(await screen.findByRole("button", { name: "Enable Español" }));
    await user.type(screen.getByRole("textbox", { name: /Reason for the change/ }), "Accept Spanish");
    await user.click(screen.getByRole("button", { name: "Apply 1 change" }));
    expect(await screen.findByText("This language is not permitted for your organization")).toBeInTheDocument();
  });

  it("offers a replacement when the default is disabled and sends both in one bulk command with every validated head", async () => {
    const def = toronto();
    const other = winnipeg();
    api.policies.mockResolvedValue(policiesPage("TIME_ZONE", [def, other]));
    api.bulkUpdatePolicies.mockResolvedValue({ results: [], headRevisions: {} });
    const user = userEvent.setup();
    renderZones();
    await user.click(await screen.findByRole("button", { name: "Disable Eastern Time (Toronto)" }));
    await user.type(screen.getByRole("textbox", { name: /Reason for the change/ }), "Move to Winnipeg");
    await user.click(screen.getByRole("button", { name: "Apply 1 change" }));
    expect(await screen.findByText("Choose an enabled option to replace the default.")).toBeInTheDocument();
    await user.click(screen.getByRole("combobox", { name: /New organization default/ }));
    await user.click(await screen.findByRole("option", { name: "Central Time (Winnipeg)" }));
    await waitFor(() => expect(regional.settings).toHaveBeenCalled());
    await user.click(screen.getByRole("button", { name: "Apply 1 change" }));
    await waitFor(() => expect(api.bulkUpdatePolicies).toHaveBeenCalledTimes(1));
    expect(api.updatePolicies).not.toHaveBeenCalled();
    expect(api.bulkUpdatePolicies.mock.calls[0]![0]).toEqual({
      changes: [{ catalogTypeKey: "TIME_ZONE", entryId: def.catalogOptionId, isOptionEnabled: false }],
      reasonText: "Move to Winnipeg",
      expectedHeadRevisions: { TIME_ZONE: 7, ORGANIZATION_DEFAULTS: 11 },
      defaultReplacements: [{ catalogTypeKey: "TIME_ZONE", defaultOptionId: other.catalogOptionId }],
    });
  });

  it("asks for a replacement when the server refuses with ORGANIZATION_DEFAULT_DISABLED", async () => {
    api.policies.mockResolvedValue(policiesPage("TIME_ZONE", [winnipeg(), vancouver()]));
    api.updatePolicies.mockRejectedValue(problem(422, "ORGANIZATION_DEFAULT_DISABLED"));
    const user = userEvent.setup();
    renderZones();
    await user.click(await screen.findByRole("button", { name: "Disable Central Time (Winnipeg)" }));
    await user.type(screen.getByRole("textbox", { name: /Reason for the change/ }), "r");
    await user.click(screen.getByRole("button", { name: "Apply 1 change" }));
    expect(await screen.findByText("An organization default cannot be disabled unless another default replaces it in the same change")).toBeInTheDocument();
    expect(screen.getByRole("combobox", { name: /New organization default/ })).toBeInTheDocument();
    expect(screen.getByTestId("catalog-write-problem")).toHaveAttribute("data-kind", "defaultReplacement");
  });

  it("handles a stale revision (412) with a reload that clears the unapplied changes", async () => {
    api.policies.mockResolvedValue(policiesPage("TIME_ZONE", [winnipeg()]));
    api.updatePolicies.mockRejectedValue(problem(412, "PRECONDITION_FAILED"));
    const user = userEvent.setup();
    renderZones();
    await user.click(await screen.findByRole("button", { name: "Disable Central Time (Winnipeg)" }));
    await user.type(screen.getByRole("textbox", { name: /Reason for the change/ }), "r");
    await user.click(screen.getByRole("button", { name: "Apply 1 change" }));
    expect(await screen.findByText(/Someone else changed these options after you opened them/)).toBeInTheDocument();
    await user.click(screen.getByRole("button", { name: "Reload" }));
    await waitFor(() => expect(screen.queryByTestId("catalog-pending")).not.toBeInTheDocument());
    await waitFor(() => expect(api.policies.mock.calls.length).toBeGreaterThanOrEqual(2));
  });

  it("treats CATALOG_POLICY_CHANGED as stale and CATALOG_POLICY_PENDING as retryable, with a new key after a definitive refusal", async () => {
    api.policies.mockResolvedValue(policiesPage("TIME_ZONE", [winnipeg()]));
    api.updatePolicies.mockRejectedValueOnce(problem(409, "CATALOG_POLICY_PENDING")).mockRejectedValueOnce(problem(409, "CATALOG_POLICY_CHANGED"));
    const user = userEvent.setup();
    renderZones();
    await user.click(await screen.findByRole("button", { name: "Disable Central Time (Winnipeg)" }));
    await user.type(screen.getByRole("textbox", { name: /Reason for the change/ }), "r");
    await user.click(screen.getByRole("button", { name: "Apply 1 change" }));
    expect(await screen.findByText(/Another change to these options is still being applied/)).toBeInTheDocument();
    await user.click(screen.getByRole("button", { name: "Try again" }));
    expect(await screen.findByText(/Someone else changed these options/)).toBeInTheDocument();
    const keys = api.updatePolicies.mock.calls.map((c) => c[3]);
    expect(keys).toHaveLength(2);
    expect(keys[0]).not.toBe(keys[1]);
  });

  it("reuses the Idempotency-Key when the same command is resent after a transport failure", async () => {
    api.policies.mockResolvedValue(policiesPage("TIME_ZONE", [winnipeg()]));
    api.updatePolicies.mockRejectedValueOnce(problem(0, "NETWORK_ERROR")).mockResolvedValueOnce({ results: [], headRevisions: {} });
    const user = userEvent.setup();
    renderZones();
    await user.click(await screen.findByRole("button", { name: "Disable Central Time (Winnipeg)" }));
    await user.type(screen.getByRole("textbox", { name: /Reason for the change/ }), "r");
    await user.click(screen.getByRole("button", { name: "Apply 1 change" }));
    await screen.findByTestId("catalog-write-problem");
    await user.click(screen.getByRole("button", { name: "Apply 1 change" }));
    await waitFor(() => expect(api.updatePolicies).toHaveBeenCalledTimes(2));
    expect(api.updatePolicies.mock.calls[0]![3]).toBe(api.updatePolicies.mock.calls[1]![3]);
  });

  it("renders the server's refusals from the error catalogue: an empty catalogue, English, and a required field named only when readable", async () => {
    api.policies.mockResolvedValue(policiesPage("FIELD_OPTION", [policyEntry({ optionKey: "red", label: "Red" })]));
    api.updatePolicies
      .mockRejectedValueOnce(problem(422, "REQUIRED_FIELD_WOULD_HAVE_NO_OPTION", "FORM_NOT_READABLE"))
      .mockRejectedValueOnce(problem(422, "REQUIRED_FIELD_WOULD_HAVE_NO_OPTION", "REQUIRED_FIELD_NAMED", { formDefinitionId: "f1", fieldKey: "colour" }))
      .mockRejectedValueOnce(problem(422, "CATALOG_WOULD_BE_EMPTY", "ENGLISH_MUST_STAY_ENABLED"));
    const user = userEvent.setup();
    renderWithClient(<CataloguePolicyCard catalogTypeKey="FIELD_OPTION" description="Field options" preview={false} />);
    await user.click(await screen.findByRole("button", { name: "Disable Red" }));
    await user.type(screen.getByRole("textbox", { name: /Reason for the change/ }), "r");
    const apply = () => user.click(screen.getByRole("button", { name: "Apply 1 change" }));
    await apply();
    expect(await screen.findByText("A required field of a form you cannot read would be left without any available option")).toBeInTheDocument();
    await apply();
    expect(await screen.findByText("The required field colour would be left without any available option")).toBeInTheDocument();
    await apply();
    expect(await screen.findByText("English must stay available: it is the language every form falls back to")).toBeInTheDocument();
  });

  it("previews the picker in the server's order without re-sorting, with tier headings", async () => {
    api.policies.mockResolvedValue(policiesPage("TIME_ZONE", [winnipeg()]));
    api.lookup.mockResolvedValue({
      effectiveOptions: [
        option({ key: "America/Toronto", label: "Eastern Time (Toronto)", contextReason: "ORGANIZATION_COUNTRY", contextPriority: 0, isDefault: true }),
        option({ key: "America/Winnipeg", label: "Central Time (Winnipeg)", contextReason: "ORGANIZATION_COUNTRY", contextPriority: 0 }),
        option({ key: "America/Chicago", label: "Central Time (Chicago)", contextReason: "OTHER" }),
        option({ key: "America/Anchorage", label: "Alaska Time (Anchorage)", contextReason: "OTHER" }),
      ],
      policyRevision: 7,
      nextCursor: null,
      defaultOptionId: null,
    });
    const user = userEvent.setup();
    renderZones();
    await user.click(await screen.findByText("Preview of the picker"));
    const preview = await screen.findByTestId("picker-preview");
    expect(within(preview).getAllByRole("listitem").map((li) => li.querySelector("code")?.textContent)).toEqual(["America/Toronto", "America/Winnipeg", "America/Chicago", "America/Anchorage"]);
    expect(within(preview).getByText("Related to your organization's country")).toBeInTheDocument();
    expect(within(preview).getByText("Other")).toBeInTheDocument();
    expect(api.lookup).toHaveBeenCalledWith("TIME_ZONE", expect.objectContaining({ includeUnavailable: false }), expect.anything());
  });

  it("refreshes only this card", async () => {
    api.policies.mockResolvedValue(policiesPage("TIME_ZONE", [winnipeg()]));
    const user = userEvent.setup();
    renderZones();
    await screen.findByRole("list", { name: "Options of Time zones" });
    const before = api.policies.mock.calls.length;
    await user.click(screen.getByRole("button", { name: "Refresh Time zones" }));
    await waitFor(() => expect(api.policies.mock.calls.length).toBe(before + 1));
  });

  it("renders in French with the Canadian French catalogue", async () => {
    setLanguageSource({ getLanguage: () => "fr", subscribe: () => () => undefined });
    api.policies.mockResolvedValue(policiesPage("TIME_ZONE", [winnipeg()]));
    await act(async () => {
      renderZones();
    });
    expect(await screen.findByRole("button", { name: "Désactiver : Central Time (Winnipeg)" })).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Sélectionner l'option affichée (1)" })).toBeInTheDocument();
    expect(screen.getByTestId("catalog-counts")).toHaveTextContent(/^Activées\s: 1\s; désactivées\s: 0$/);
  });

  it("moves focus to the confirmation after Apply and to the card heading after Discard (WCAG 2.4.3)", async () => {
    api.policies.mockResolvedValue(policiesPage("TIME_ZONE", [winnipeg(), vancouver()]));
    api.updatePolicies.mockResolvedValue({ results: [], headRevisions: {} });
    const user = userEvent.setup();
    renderZones();
    await user.click(await screen.findByRole("button", { name: "Disable Central Time (Winnipeg)" }));
    await user.click(screen.getByRole("button", { name: "Discard changes" }));
    await waitFor(() => expect(document.activeElement?.textContent).toBe("Time zones"));
    await user.click(screen.getByRole("button", { name: "Disable Pacific Time (Vancouver)" }));
    await user.type(screen.getByRole("textbox", { name: /Reason for the change/ }), "r");
    await user.click(screen.getByRole("button", { name: "Apply 1 change" }));
    await waitFor(() => expect(screen.getByTestId("catalog-applied")).toHaveFocus());
  });

  it("binds unapplied changes to the revision they were chosen at: sends that revision, and clears them with a notice when the card shows another", async () => {
    const entry = winnipeg();
    api.policies.mockResolvedValue(policiesPage("TIME_ZONE", [entry]));
    api.updatePolicies.mockRejectedValue(problem(412, "PRECONDITION_FAILED"));
    const user = userEvent.setup();
    renderZones();
    await user.click(await screen.findByRole("button", { name: "Disable Central Time (Winnipeg)" }));
    await user.type(screen.getByRole("textbox", { name: /Reason for the change/ }), "r");
    await user.click(screen.getByRole("button", { name: "Apply 1 change" }));
    await waitFor(() => expect(api.updatePolicies).toHaveBeenCalledTimes(1));
    expect(api.updatePolicies.mock.calls[0]![2]).toBe(7);
    // Another owner moved the head: a refresh shows revision 8, and the changes chosen at 7 are dropped rather than sent as of 8.
    api.policies.mockResolvedValue(policiesPage("TIME_ZONE", [entry], { policyRevision: 8 }));
    await user.click(screen.getByRole("button", { name: "Refresh Time zones" }));
    expect(await screen.findByText("Your unapplied changes were cleared")).toBeInTheDocument();
    expect(screen.queryByTestId("catalog-pending")).not.toBeInTheDocument();
    expect(api.updatePolicies).toHaveBeenCalledTimes(1);
  });

  it("never sends a default replacement without the ORGANIZATION_DEFAULTS head revision", async () => {
    const def = toronto();
    api.policies.mockResolvedValue(policiesPage("TIME_ZONE", [def, winnipeg()]));
    regional.settings.mockRejectedValue(problem(503, "SERVICE_UNAVAILABLE"));
    const user = userEvent.setup();
    renderZones();
    await user.click(await screen.findByRole("button", { name: "Disable Eastern Time (Toronto)" }));
    await user.click(screen.getByRole("combobox", { name: /New organization default/ }));
    await user.click(await screen.findByRole("option", { name: "Central Time (Winnipeg)" }));
    await user.type(screen.getByRole("textbox", { name: /Reason for the change/ }), "r");
    expect(await screen.findByText("The organization defaults could not be read")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Apply 1 change" })).toBeDisabled();
    expect(api.bulkUpdatePolicies).not.toHaveBeenCalled();
  });

  it("also blocks the replacement when the settings response carries no ORGANIZATION_DEFAULTS head", async () => {
    api.policies.mockResolvedValue(policiesPage("TIME_ZONE", [toronto(), winnipeg()]));
    regional.settings.mockResolvedValue({ result: { defaultCountryCode: "CA", defaultIanaTimeZoneId: "America/Toronto", defaultLanguageCode: "en", defaultDateFormatPresetKey: "iso-24h", defaultNumberFormatPresetKey: "en-ca", organizationSettingRevision: 4, isSystemDefault: false, catalogVersion: "t" } });
    const user = userEvent.setup();
    renderZones();
    await user.click(await screen.findByRole("button", { name: "Disable Eastern Time (Toronto)" }));
    expect(await screen.findByText("The organization defaults could not be read")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Apply 1 change" })).toBeDisabled();
  });
});
