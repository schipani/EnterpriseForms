import { screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { axeViolations, option, problem, renderWithClient } from "./catalogues/catalogueTestSupport";

/** PG-043 under C14b (WP-0 §3.6, §3.11): enabled-only pickers in server order, region, optional reason, expected head revisions. */

// User-event interactions over Radix controls are slow on a loaded CI machine; the default 5 s is too tight.
vi.setConfig({ testTimeout: 30_000 });

const regional = { settings: vi.fn(), updateSettings: vi.fn(), countries: vi.fn(), timeZones: vi.fn(), languages: vi.fn(), dateFormats: vi.fn(), numberFormats: vi.fn() };
const catalogueApi = { lookup: vi.fn() };

vi.mock("../api/catalogueApi", async (importOriginal) => ({ ...(await importOriginal<typeof import("../api/catalogueApi")>()), useCatalogueApi: () => catalogueApi }));
vi.mock("@enterpriseforms/app-runtime", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@enterpriseforms/app-runtime")>()),
  // Countries come through the shared typed client (catalogue.page); the other catalogues through useCatalog (regional.* first page).
  useApi: () => ({ regional, catalogue: { page: (endpointKey: string) => (endpointKey === "catalog.countries" ? regional.countries() : Promise.reject(new Error(endpointKey))), listOptions: vi.fn() } }),
  useSession: () => ({ hasCapability: () => true, session: { organizationId: "org-1" } }),
}));

const { RegionalSettingsCard, expectedHeads } = await import("./RegionalSettingsCard");

const NA_ID = "0199a2b3-c4d5-7e6f-8123-4567890a0001";
const settings = { defaultCountryCode: "CA", defaultIanaTimeZoneId: "America/Toronto", defaultLanguageCode: "en", defaultDateFormatPresetKey: "iso-24h", defaultNumberFormatPresetKey: "en-ca", organizationSettingRevision: 4, isSystemDefault: false, catalogVersion: "t", defaultRegionId: null, defaultRegionCode: null, headRevisions: { ORGANIZATION_DEFAULTS: 21, COUNTRY: 1, TIME_ZONE: 1 } };

beforeEach(() => {
  vi.clearAllMocks();
  regional.settings.mockResolvedValue({ result: settings });
  regional.countries.mockResolvedValue({ result: { catalogVersion: "t", countries: [{ countryCode: "CA", countryDisplayName: "Canada", geographicRegionCode: "NorthAmerica", displaySortOrder: 1 }], policyRevision: 3, effectiveOptions: [option({ key: "CA", label: "Canada", parentKey: "NorthAmerica" }), option({ key: "US", label: "United States", parentKey: "NorthAmerica" })], nextCursor: null } });
  // Server order: the organization's tier first; deliberately not alphabetical and not by sort order, to prove there is no client re-sort.
  regional.timeZones.mockResolvedValue({
    result: {
      catalogVersion: "t",
      organizationCountryCode: "CA",
      timeZones: [],
      policyRevision: 5,
      effectiveOptions: [option({ key: "America/Winnipeg", label: "Central Time (Winnipeg)", databaseSortOrder: 2 }), option({ key: "America/Toronto", label: "Eastern Time (Toronto)", databaseSortOrder: 1 })],
      nextCursor: null,
    },
  });
  regional.languages.mockResolvedValue({ result: { catalogVersion: "t", languages: [{ languageCode: "en", languageDisplayName: "English", nativeLanguageName: "English", displaySortOrder: 1 }, { languageCode: "fr", languageDisplayName: "French", nativeLanguageName: "Français", displaySortOrder: 2 }], policyRevision: 2, effectiveOptions: [option({ key: "en", label: "English", nativeName: "English" })], nextCursor: null } });
  regional.dateFormats.mockResolvedValue({ result: { catalogVersion: "t", presets: [{ dateFormatPresetKey: "iso-24h", presetDisplayName: "2026-11-03, 24-hour clock", intlLocaleTag: "en-CA", monthStyle: "2-digit", hourCycle: "h23", displaySortOrder: 1 }], policyRevision: 1, effectiveOptions: [option({ key: "iso-24h", label: "2026-11-03, 24-hour clock" })], nextCursor: null } });
  regional.numberFormats.mockResolvedValue({ result: { catalogVersion: "t", presets: [{ numberFormatPresetKey: "en-ca", presetDisplayName: "1,234.56 (Canada, English)", intlLocaleTag: "en-CA", exampleText: "1,234.56", displaySortOrder: 1 }], policyRevision: 1, effectiveOptions: [option({ key: "en-ca", label: "1,234.56 (Canada, English)" })], nextCursor: null } });
  catalogueApi.lookup.mockResolvedValue({ effectiveOptions: [option({ id: NA_ID, key: "NorthAmerica", label: "North America" })], policyRevision: 6, nextCursor: null, defaultOptionId: null });
  regional.updateSettings.mockResolvedValue({ result: { ...settings, organizationSettingRevision: 5 } });
});

describe("RegionalSettingsCard with organization catalogues (PG-043, C14b)", () => {
  it("offers only enabled options in the server's order, asks the organization context for zones and passes axe", async () => {
    const user = userEvent.setup();
    const { container } = renderWithClient(<RegionalSettingsCard />);
    await screen.findByRole("combobox", { name: /Default country/ });
    expect(regional.timeZones).toHaveBeenCalledWith(true, expect.anything());
    await user.click(screen.getByRole("combobox", { name: /Default time zone/ }));
    const listbox = await screen.findByRole("listbox");
    expect(within(listbox).getAllByRole("option").map((o) => o.textContent)).toEqual(["Central Time (Winnipeg) · America/Winnipeg", "Eastern Time (Toronto) · America/Toronto"]);
    await user.keyboard("{Escape}");
    expect(await axeViolations(container)).toEqual([]);
  });

  it("adds the region picker and sends the region, an optional reason and every validated head revision", async () => {
    const user = userEvent.setup();
    renderWithClient(<RegionalSettingsCard />);
    await user.click(await screen.findByRole("combobox", { name: /Default region/ }));
    await user.click(await screen.findByRole("option", { name: "North America" }));
    await user.type(screen.getByRole("textbox", { name: /Reason for the change \(optional\)/ }), "Head office region");
    await user.click(screen.getByRole("button", { name: "Save regional defaults" }));
    await waitFor(() => expect(regional.updateSettings).toHaveBeenCalled());
    expect(regional.updateSettings).toHaveBeenCalledWith(
      {
        defaultCountryCode: "CA",
        defaultIanaTimeZoneId: "America/Toronto",
        defaultLanguageCode: "en",
        defaultDateFormatPresetKey: "iso-24h",
        defaultNumberFormatPresetKey: "en-ca",
        defaultRegionId: NA_ID,
        reasonText: "Head office region",
        expectedHeadRevisions: { ORGANIZATION_DEFAULTS: 21, REGION: 6, COUNTRY: 3, TIME_ZONE: 5, LANGUAGE: 2, DATE_FORMAT: 1, NUMBER_FORMAT: 1 },
      },
      21,
    );
  });

  it("keeps a default the organization has since disabled visible and marked, and warns before saving", async () => {
    regional.settings.mockResolvedValue({ result: { ...settings, defaultIanaTimeZoneId: "Europe/Rome" } });
    const user = userEvent.setup();
    renderWithClient(<RegionalSettingsCard />);
    expect(await screen.findByText("A current default is no longer available")).toBeInTheDocument();
    await user.click(screen.getByRole("combobox", { name: /Default time zone/ }));
    const disabled = await screen.findByRole("option", { name: "Europe/Rome (Disabled by organization)" });
    expect(disabled).toHaveAttribute("aria-disabled", "true");
  });

  it("marks a disabled default language and keeps it unselectable", async () => {
    regional.settings.mockResolvedValue({ result: { ...settings, defaultLanguageCode: "fr" } });
    renderWithClient(<RegionalSettingsCard area="language" />);
    const group = await screen.findByRole("group", { name: "Default language" });
    expect(within(group).getAllByRole("radio").map((r) => r.getAttribute("value"))).toEqual(["en", "fr"]);
    expect(within(group).getByRole("radio", { name: /Français/ })).toBeDisabled();
    expect(within(group).getByText(/\(Disabled by organization\)/)).toBeInTheDocument();
  });

  it("shows ORGANIZATION_DEFAULT_DISABLED and offers a reload after a stale catalogue revision", async () => {
    regional.updateSettings.mockRejectedValueOnce(problem(422, "ORGANIZATION_DEFAULT_DISABLED")).mockRejectedValueOnce(problem(409, "CATALOG_POLICY_CHANGED"));
    const user = userEvent.setup();
    renderWithClient(<RegionalSettingsCard />);
    await user.click(await screen.findByRole("button", { name: "Save regional defaults" }));
    expect(await screen.findByText("An organization default cannot be disabled unless another default replaces it in the same change")).toBeInTheDocument();
    await user.click(screen.getByRole("button", { name: "Save regional defaults" }));
    expect(await screen.findByText(/Someone else changed these options/)).toBeInTheDocument();
    await user.click(screen.getByRole("button", { name: "Reload" }));
    await waitFor(() => expect(regional.settings.mock.calls.length).toBeGreaterThanOrEqual(2));
  });

  it("says CATALOG_POLICY_PENDING is retryable", async () => {
    regional.updateSettings.mockRejectedValueOnce(problem(409, "CATALOG_POLICY_PENDING"));
    const user = userEvent.setup();
    renderWithClient(<RegionalSettingsCard />);
    await user.click(await screen.findByRole("button", { name: "Save regional defaults" }));
    expect(await screen.findByText(/Another change to these options is still being applied/)).toBeInTheDocument();
    await user.click(screen.getByRole("button", { name: "Try again" }));
    await waitFor(() => expect(regional.updateSettings).toHaveBeenCalledTimes(2));
  });

  it("computes expected heads from lookups first, the settings response second, and nothing for an older server", () => {
    expect(expectedHeads({ ...settings, headRevisions: { ORGANIZATION_DEFAULTS: 2, COUNTRY: 9 } }, { COUNTRY: 3, TIME_ZONE: null })).toEqual({ ORGANIZATION_DEFAULTS: 2, COUNTRY: 3 });
    expect(expectedHeads({ ...settings, headRevisions: null }, {})).toBeUndefined();
  });
});
