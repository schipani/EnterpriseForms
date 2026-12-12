import { resetLanguageSource, setLanguageSource } from "@enterpriseforms/i18n";
import { OperationError } from "@enterpriseforms/work-queue";
import { ToastProvider } from "@enterpriseforms/ui";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import axe from "axe-core";
import type { ReactNode } from "react";
import { afterEach, beforeAll, beforeEach, describe, expect, it, vi } from "vitest";

/**
 * Phase C14b (§4G, WP-0 §3.6, AC-C14b-08): personal settings offer only the organization's enabled options, in the server's order;
 * a disabled saved Explicit value stays saved, is marked, formats with the organization default meanwhile and blocks the save of its
 * area; a browser value the organization disabled shows a notice; refusals map per setting; a pending policy change can be retried.
 */

const regional = { preferences: vi.fn(), updatePreferences: vi.fn(), timeZones: vi.fn(), languages: vi.fn(), dateFormats: vi.fn(), numberFormats: vi.fn() };

vi.mock("@enterpriseforms/app-runtime", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@enterpriseforms/app-runtime")>()),
  useApi: () => ({ regional }),
}));

vi.mock("@tanstack/react-router", () => ({
  Link: ({ children, to }: { children: ReactNode; to: string }) => <a href={to}>{children}</a>,
}));

const { RegionalPreferencesCard } = await import("./RegionalPreferencesCard");

beforeAll(() => {
  Element.prototype.hasPointerCapture ??= () => false;
  Element.prototype.releasePointerCapture ??= () => undefined;
  Element.prototype.scrollIntoView ??= () => undefined;
});
afterEach(() => resetLanguageSource());

const organizationDefaults = { defaultCountryCode: "CA", defaultIanaTimeZoneId: "America/Toronto", defaultLanguageCode: "en", defaultDateFormatPresetKey: "iso-24h", defaultNumberFormatPresetKey: "en-ca", organizationSettingRevision: 3, isSystemDefault: false, catalogVersion: "t" };
const preferences = (extra: Record<string, unknown> = {}) => ({
  timeZonePreferenceMode: "OrganizationDefault",
  ianaTimeZoneId: null,
  dateFormatPreferenceMode: "OrganizationDefault",
  dateFormatPresetKey: null,
  numberFormatPreferenceMode: "OrganizationDefault",
  numberFormatPresetKey: null,
  languagePreferenceMode: "OrganizationDefault",
  languageCode: null,
  preferenceRevision: 4,
  organizationDefaults,
  ...extra,
});
const option = (key: string, label: string, index: number, extra: Record<string, unknown> = {}) => ({ id: `0199a2b3-c4d5-7e6f-8123-${String(index).padStart(12, "0")}`, key, label, databaseSortOrder: index, contextPriority: 0, contextReason: "ORGANIZATION_COUNTRY", effectiveSortOrder: index, isDefault: false, availabilityStatus: "Available", ...extra });

function renderCard(area: "regional" | "language" = "regional") {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <main>
        <RegionalPreferencesCard area={area} />
      </main>
    </QueryClientProvider>,
    { wrapper: ToastProvider },
  );
}

beforeEach(() => {
  vi.clearAllMocks();
  // Ontario organization (§4G scenario 1): only Toronto and Winnipeg are enabled; the legacy list still holds every zone.
  regional.timeZones.mockResolvedValue({
    result: {
      catalogVersion: "t",
      organizationCountryCode: "CA",
      timeZones: [
        { ianaTimeZoneId: "America/Toronto", timeZoneDisplayName: "Eastern Time (Toronto)", countryCodes: ["CA"], timeZoneSortOrder: 1, contextPriority: 0 },
        { ianaTimeZoneId: "America/Winnipeg", timeZoneDisplayName: "Central Time (Winnipeg)", countryCodes: ["CA"], timeZoneSortOrder: 2, contextPriority: 0 },
        { ianaTimeZoneId: "America/Vancouver", timeZoneDisplayName: "Pacific Time (Vancouver)", countryCodes: ["CA"], timeZoneSortOrder: 4, contextPriority: 0 },
        { ianaTimeZoneId: "Europe/Rome", timeZoneDisplayName: "Central European Time (Rome)", countryCodes: ["IT"], timeZoneSortOrder: 27, contextPriority: 1 },
      ],
      policyRevision: 2,
      effectiveOptions: [option("America/Toronto", "Eastern Time (Toronto)", 0, { isDefault: true }), option("America/Winnipeg", "Central Time (Winnipeg)", 1)],
      nextCursor: null,
    },
  });
  regional.languages.mockResolvedValue({ result: { catalogVersion: "t", languages: [{ languageCode: "en", languageDisplayName: "English", nativeLanguageName: "English", displaySortOrder: 1 }, { languageCode: "fr", languageDisplayName: "French", nativeLanguageName: "Français", displaySortOrder: 2 }, { languageCode: "es", languageDisplayName: "Spanish", nativeLanguageName: "Español", displaySortOrder: 3 }], policyRevision: 1, effectiveOptions: [option("en", "English", 0), option("fr", "Français", 1)], nextCursor: null } });
  regional.dateFormats.mockResolvedValue({ result: { catalogVersion: "t", presets: [{ dateFormatPresetKey: "iso-24h", presetDisplayName: "2026-11-03, 24-hour clock", intlLocaleTag: "en-CA", monthStyle: "2-digit", hourCycle: "h23", displaySortOrder: 1 }, { dateFormatPresetKey: "mdy-12h", presetDisplayName: "11/03/2026, 12-hour clock", intlLocaleTag: "en-US", monthStyle: "2-digit", hourCycle: "h12", displaySortOrder: 4 }], policyRevision: 1, effectiveOptions: [option("iso-24h", "2026-11-03, 24-hour clock", 0)], nextCursor: null } });
  regional.numberFormats.mockResolvedValue({ result: { catalogVersion: "t", presets: [{ numberFormatPresetKey: "en-ca", presetDisplayName: "1,234.56 (Canada, English)", intlLocaleTag: "en-CA", exampleText: "1,234.56", displaySortOrder: 1 }, { numberFormatPresetKey: "en-us", presetDisplayName: "1,234.56 (United States)", intlLocaleTag: "en-US", exampleText: "1,234.56", displaySortOrder: 3 }], policyRevision: 1, effectiveOptions: [option("en-ca", "1,234.56 (Canada, English)", 0)], nextCursor: null } });
});

describe("personal settings under organization availability (§4G)", () => {
  it("offers exactly the enabled zones in the server's order, marking the organization default (AC-C14b-03)", async () => {
    regional.preferences.mockResolvedValue({ result: preferences({ timeZonePreferenceMode: "Explicit", ianaTimeZoneId: "America/Winnipeg" }) });
    renderCard();
    const picker = await screen.findByRole("combobox", { name: "My time zone" });
    fireEvent.keyDown(picker, { key: "ArrowDown" });
    const names = within(screen.getByRole("listbox")).getAllByRole("option").map((item) => item.textContent);
    expect(names).toEqual(["Eastern Time (Toronto) · America/TorontoOrganization default", "Central Time (Winnipeg) · America/Winnipeg"]);
  });

  it("a saved Explicit value the organization disabled stays saved, is marked, formats with the default and blocks the save", async () => {
    const user = userEvent.setup();
    regional.preferences.mockResolvedValue({ result: preferences({ timeZonePreferenceMode: "Explicit", ianaTimeZoneId: "Europe/Rome", timeZoneAvailabilityStatus: "DisabledByOrganization" }) });
    renderCard();
    const picker = await screen.findByRole("combobox", { name: "My time zone" });
    expect(picker).toHaveTextContent(/Europe\/Rome \(Disabled by organization\)/);
    expect(screen.getByText(/Your organization has disabled the time zone you chose/)).toBeInTheDocument();
    // The preview formats with the organization default meanwhile.
    expect(screen.getByTestId("preview-zone")).toHaveTextContent("America/Toronto");
    // Changing only the date format still cannot be saved while the disabled zone is held (§4G).
    await user.click(screen.getAllByRole("radio", { name: /^Use browser settings/ })[1]!);
    await user.click(screen.getByRole("button", { name: "Save preferences" }));
    expect(regional.updatePreferences).not.toHaveBeenCalled();
    expect(screen.getAllByText("Choose an available option: your organization has disabled the saved one.").length).toBeGreaterThan(0);
    // Switching away from Explicit is always allowed.
    await user.click(screen.getAllByRole("radio", { name: /^Use organization default/ })[0]!);
    regional.updatePreferences.mockResolvedValue({ result: preferences({ preferenceRevision: 5 }) });
    await user.click(screen.getByRole("button", { name: "Save preferences" }));
    await waitFor(() => expect(regional.updatePreferences).toHaveBeenCalledTimes(1));
  });

  it("a browser value the organization disabled shows a notice and the organization default is used; the mode is unchanged", async () => {
    // jsdom reports en-US; the en-us number preset exists and is not enabled.
    regional.preferences.mockResolvedValue({ result: preferences({ numberFormatPreferenceMode: "BrowserDefault" }) });
    renderCard();
    expect(await screen.findByText(/Your browser's number format is not available in your organization/)).toBeInTheDocument();
    expect(screen.getAllByRole("radio", { name: /^Use browser settings/ })[2]).toBeChecked();
  });

  it("maps a PREFERENCE_VALUE_DISABLED refusal to its setting, and offers a retry while a policy change is pending", async () => {
    const user = userEvent.setup();
    regional.preferences.mockResolvedValue({ result: preferences({ timeZonePreferenceMode: "Explicit", ianaTimeZoneId: "America/Toronto" }) });
    regional.updatePreferences.mockRejectedValueOnce(new OperationError({ type: "failed", operationId: "op-1", status: 422, errorCode: "ORGANIZATION_OPTION_DISABLED", retryable: false, problem: { title: "ORGANIZATION_OPTION_DISABLED", reason: "PREFERENCE_VALUE_DISABLED", unavailable_options: [{ field_key: "ianaTimeZoneId", field_option_id: "", reason: "ORGANIZATION_OPTION_DISABLED" }] } as never }));
    renderCard();
    await screen.findByRole("combobox", { name: "My time zone" });
    await user.click(screen.getByRole("button", { name: "Save preferences" }));
    expect(await screen.findByText("Choose an available option: your organization has disabled the saved one.")).toBeInTheDocument();
    regional.updatePreferences.mockRejectedValueOnce(new OperationError({ type: "failed", operationId: "op-2", status: 409, errorCode: "CATALOG_POLICY_PENDING", retryable: true, problem: { title: "CATALOG_POLICY_PENDING" } as never }));
    await user.click(screen.getByRole("button", { name: "Save preferences" }));
    const retry = await screen.findByRole("button", { name: "Try again" });
    regional.updatePreferences.mockResolvedValue({ result: preferences({ preferenceRevision: 5 }) });
    await user.click(retry);
    await waitFor(() => expect(regional.updatePreferences).toHaveBeenCalledTimes(3));
  });

  it("the language tab offers enabled languages only and marks a saved disabled one, in French", async () => {
    setLanguageSource({ getLanguage: () => "fr", subscribe: () => () => undefined });
    regional.preferences.mockResolvedValue({ result: preferences({ languagePreferenceMode: "Explicit", languageCode: "es", languageAvailabilityStatus: "DisabledByOrganization" }) });
    const { container } = renderCard("language");
    const spanish = await screen.findByRole("radio", { name: /Español/ });
    expect(spanish).toBeDisabled();
    expect(screen.getByText(/Désactivée par l'organisation/)).toBeInTheDocument();
    expect(screen.getByText(/Votre organisation a désactivé la valeur que vous aviez choisie \(langue\)/)).toBeInTheDocument();
    const result = await axe.run(container, { rules: { "color-contrast": { enabled: false } } });
    expect(result.violations.map((violation) => violation.id)).toEqual([]);
  });

  it("M-1: a disabled value held on the OTHER page is shown here, named, with a link, and blocks the save visibly", async () => {
    const user = userEvent.setup();
    regional.preferences.mockResolvedValue({ result: preferences({ languagePreferenceMode: "Explicit", languageCode: "es", languageAvailabilityStatus: "DisabledByOrganization" }) });
    renderCard("regional");
    expect(await screen.findByText(/Your organization has disabled the language you chose on another page/)).toBeInTheDocument();
    expect(screen.getByRole("link", { name: "Open Language" })).toHaveAttribute("href", "/app/user/language");
    await user.click(screen.getByRole("button", { name: "Save preferences" }));
    expect(regional.updatePreferences).not.toHaveBeenCalled();
  });

  it("M-1: a refusal for the other page's setting is never silent", async () => {
    const user = userEvent.setup();
    regional.preferences.mockResolvedValue({ result: preferences() });
    regional.updatePreferences.mockRejectedValueOnce(new OperationError({ type: "failed", operationId: "op-3", status: 422, errorCode: "ORGANIZATION_OPTION_DISABLED", retryable: false, problem: { title: "ORGANIZATION_OPTION_DISABLED", reason: "PREFERENCE_VALUE_DISABLED", unavailable_options: [{ field_key: "languageCode", field_option_id: "", reason: "ORGANIZATION_OPTION_DISABLED" }] } as never }));
    renderCard("regional");
    await user.click(await screen.findByRole("button", { name: "Save preferences" }));
    expect(await screen.findByText(/Your organization has disabled the language you chose on another page/)).toBeInTheDocument();
  });

  it("N-4: the language page lists languages in the server's order, not by the legacy sort", async () => {
    regional.languages.mockResolvedValueOnce({ result: { catalogVersion: "t", languages: [{ languageCode: "en", languageDisplayName: "English", nativeLanguageName: "English", displaySortOrder: 1 }, { languageCode: "fr", languageDisplayName: "French", nativeLanguageName: "Français", displaySortOrder: 2 }], policyRevision: 1, effectiveOptions: [option("fr", "Français", 0), option("en", "English", 1)], nextCursor: null } });
    regional.preferences.mockResolvedValue({ result: preferences({ languagePreferenceMode: "Explicit", languageCode: "fr" }) });
    renderCard("language");
    const group = await screen.findByRole("group", { name: "My language" });
    expect(within(group).getAllByRole("radio").map((radio) => (radio as HTMLInputElement).value)).toEqual(["fr", "en"]);
  });
});
