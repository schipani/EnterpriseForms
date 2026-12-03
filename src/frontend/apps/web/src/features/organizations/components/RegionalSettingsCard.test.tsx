import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { resetLanguageSource, setLanguageSource } from "@enterpriseforms/i18n";
import { render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

const regional = {
  settings: vi.fn(),
  updateSettings: vi.fn(),
  countries: vi.fn(),
  timeZones: vi.fn(),
  languages: vi.fn(),
  dateFormats: vi.fn(),
  numberFormats: vi.fn(),
};
let capabilities: string[] = ["organization.manage"];
const catalogueApi = { lookup: vi.fn() };

vi.mock("../api/catalogueApi", async (importOriginal) => ({ ...(await importOriginal<typeof import("../api/catalogueApi")>()), useCatalogueApi: () => catalogueApi }));

vi.mock("@enterpriseforms/app-runtime", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@enterpriseforms/app-runtime")>()),
  // Countries come through the shared typed client (catalogue.page); the other catalogues through useCatalog (regional.* first page).
  useApi: () => ({ regional, catalogue: { page: (endpointKey: string) => (endpointKey === "catalog.countries" ? regional.countries() : Promise.reject(new Error(endpointKey))), listOptions: vi.fn() } }),
  useSession: () => ({ hasCapability: (c: string) => capabilities.includes(c), session: { organizationId: "org-1" } }),
}));

const { RegionalSettingsCard } = await import("./RegionalSettingsCard");

function renderCard(area: "regional" | "language" = "regional") {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <RegionalSettingsCard area={area} />
    </QueryClientProvider>,
  );
}

beforeEach(() => {
  vi.clearAllMocks();
  capabilities = ["organization.manage"];
  // A pre-C14b server: the region lookup does not exist yet (501), so the card keeps its earlier behaviour without a region picker.
  catalogueApi.lookup.mockRejectedValue(new Error("CATALOG_FEATURE_NOT_IMPLEMENTED"));
  regional.settings.mockResolvedValue({ result: { defaultCountryCode: "CA", defaultIanaTimeZoneId: "America/Toronto", defaultLanguageCode: "en", defaultDateFormatPresetKey: "iso-24h", defaultNumberFormatPresetKey: "en-ca", organizationSettingRevision: 0, isSystemDefault: true, catalogVersion: "t", headRevisions: { ORGANIZATION_DEFAULTS: 7 } } });
  regional.countries.mockResolvedValue({ result: { catalogVersion: "t", countries: [{ countryCode: "CA", countryDisplayName: "Canada", geographicRegionCode: "NorthAmerica", displaySortOrder: 1 }, { countryCode: "IT", countryDisplayName: "Italy", geographicRegionCode: "Europe", displaySortOrder: 8 }] } });
  regional.timeZones.mockResolvedValue({ result: { catalogVersion: "t", organizationCountryCode: null, timeZones: [{ ianaTimeZoneId: "America/Toronto", timeZoneDisplayName: "Eastern Time (Toronto)", countryCodes: ["CA"], timeZoneSortOrder: 1, contextPriority: 1 }, { ianaTimeZoneId: "Europe/Rome", timeZoneDisplayName: "Central European Time (Rome)", countryCodes: ["IT"], timeZoneSortOrder: 27, contextPriority: 1 }] } });
  regional.languages.mockResolvedValue({ result: { catalogVersion: "t", languages: [{ languageCode: "en", languageDisplayName: "English", nativeLanguageName: "English", displaySortOrder: 1 }] } });
  regional.dateFormats.mockResolvedValue({ result: { catalogVersion: "t", presets: [{ dateFormatPresetKey: "iso-24h", presetDisplayName: "2026-11-03, 24-hour clock", intlLocaleTag: "en-CA", monthStyle: "2-digit", hourCycle: "h23", displaySortOrder: 1 }] } });
  regional.numberFormats.mockResolvedValue({ result: { catalogVersion: "t", presets: [{ numberFormatPresetKey: "en-ca", presetDisplayName: "1,234.56 (Canada, English)", intlLocaleTag: "en-CA", exampleText: "1,234.56", displaySortOrder: 1 }] } });
});

const TEN = [
  { languageCode: "ru", languageDisplayName: "Russian", nativeLanguageName: "Русский", displaySortOrder: 10 },
  { languageCode: "en", languageDisplayName: "English", nativeLanguageName: "English", displaySortOrder: 1 },
  { languageCode: "ar", languageDisplayName: "Arabic", nativeLanguageName: "العربية", displaySortOrder: 8 },
  { languageCode: "fr", languageDisplayName: "French", nativeLanguageName: "Français", displaySortOrder: 2 },
  { languageCode: "es", languageDisplayName: "Spanish", nativeLanguageName: "Español", displaySortOrder: 3 },
  { languageCode: "hi", languageDisplayName: "Hindi", nativeLanguageName: "हिन्दी", displaySortOrder: 9 },
  { languageCode: "it", languageDisplayName: "Italian", nativeLanguageName: "Italiano", displaySortOrder: 4 },
  { languageCode: "zh-Hans", languageDisplayName: "Simplified Chinese", nativeLanguageName: "简体中文", displaySortOrder: 5 },
  { languageCode: "pt", languageDisplayName: "Portuguese", nativeLanguageName: "Português", displaySortOrder: 7 },
  { languageCode: "de", languageDisplayName: "German", nativeLanguageName: "Deutsch", displaySortOrder: 6 },
];
const ORDER = ["en", "fr", "es", "it", "zh-Hans", "de", "pt", "ar", "hi", "ru"];

afterEach(() => resetLanguageSource());

describe("RegionalSettingsCard", () => {
  it("lists the ten languages for the organization default in catalog order by native name with their own lang and dir (AC-C14-26)", async () => {
    const user = userEvent.setup();
    regional.languages.mockResolvedValue({ result: { catalogVersion: "t", languages: TEN } });
    renderCard("language");
    const group = await screen.findByRole("group", { name: "Default language" });
    expect(within(group).getAllByRole("radio").map((r) => r.getAttribute("value"))).toEqual(ORDER);
    expect(within(group).getByRole("radio", { checked: true })).toHaveAttribute("value", "en");
    const native = [...group.querySelectorAll("label span[lang]")];
    expect(native.map((n) => [n.textContent, n.getAttribute("lang"), n.getAttribute("dir")])).toEqual(TEN.slice().sort((a, b) => a.displaySortOrder - b.displaySortOrder).map((l) => [l.nativeLanguageName, l.languageCode, l.languageCode === "ar" ? "rtl" : "ltr"]));
    await user.click(within(group).getByRole("radio", { name: /^Français/ }));
    await user.click(screen.getByRole("button", { name: "Save default language" }));
    await waitFor(() => expect(regional.updateSettings).toHaveBeenCalledWith(expect.objectContaining({ defaultLanguageCode: "fr" }), 7));
  });

  it("is read only for the language too: every language choice is disabled without the owner capability", async () => {
    capabilities = ["security.administer"];
    regional.languages.mockResolvedValue({ result: { catalogVersion: "t", languages: TEN } });
    renderCard("language");
    const group = await screen.findByRole("group", { name: "Default language" });
    expect(within(group).getAllByRole("radio").every((r) => (r as HTMLInputElement).disabled)).toBe(true);
    expect(screen.getByText("Only an organization owner can change the default language.")).toBeInTheDocument();
  });

  it("renders in French: countries through Intl.DisplayNames, presets from the catalog, zones by localized name and IANA id, language names native", async () => {
    setLanguageSource({ getLanguage: () => "fr", subscribe: () => () => undefined });
    renderCard();
    expect(await screen.findByRole("region", { name: "Valeurs régionales par défaut" })).toBeInTheDocument();
    expect(screen.getByText("Pas encore enregistré — valeurs canadiennes par défaut affichées")).toBeInTheDocument();
    expect(screen.getByRole("combobox", { name: /Pays par défaut/ })).toHaveTextContent("Canada");
    expect(screen.getByRole("combobox", { name: /Fuseau horaire par défaut/ })).toHaveTextContent("Heure de l’Est nord-américain · America/Toronto");
    expect(screen.getByRole("combobox", { name: /Format de date par défaut/ })).toHaveTextContent("2026-11-03, horloge de 24 heures");
    expect(screen.getByRole("combobox", { name: /Format des nombres par défaut/ })).toHaveTextContent("1,234.56 (Canada, anglais)");
    expect(screen.getByRole("button", { name: "Enregistrer les valeurs régionales par défaut" })).toBeInTheDocument();
    expect(screen.getByRole("region", { name: "Aperçu" })).toBeInTheDocument();
  });

  it("names a European country in French with its region", async () => {
    setLanguageSource({ getLanguage: () => "fr", subscribe: () => () => undefined });
    regional.settings.mockResolvedValue({ result: { defaultCountryCode: "IT", defaultIanaTimeZoneId: "Europe/Rome", defaultLanguageCode: "en", defaultDateFormatPresetKey: "iso-24h", defaultNumberFormatPresetKey: "en-ca", organizationSettingRevision: 1200, isSystemDefault: false, catalogVersion: "t" } });
    renderCard();
    expect(await screen.findByRole("combobox", { name: /Pays par défaut/ })).toHaveTextContent("Italie (Europe)");
    expect(screen.getByText(/^Révision 1.200$/)).toBeInTheDocument();
  });

  it("starts from the Canadian default, says it is not yet saved, and previews it", async () => {
    renderCard();
    expect(await screen.findByText("Not yet saved — showing the Canadian default")).toBeInTheDocument();
    expect(screen.getByRole("combobox", { name: /Default country/ })).toHaveTextContent("Canada");
    expect(screen.getByTestId("preview-zone")).toHaveTextContent("America/Toronto (UTC−04:00 on the sample date)");
    expect(screen.getByTestId("preview-numbers")).toHaveTextContent("1,234,567.89");
  });

  it("lays the form and a fixed-width (28rem) preview side by side on wide screens and stacks them on narrow ones, and has no language field", async () => {
    renderCard();
    const form = await screen.findByRole("region", { name: "Regional defaults" });
    const grid = form.parentElement!;
    expect(grid.className).toContain("grid-cols-1");
    expect(grid.className).toContain("xl:grid-cols-[minmax(0,1fr)_28rem]");
    expect(grid.className).toContain("items-start");
    expect(screen.getByRole("region", { name: "Preview" }).parentElement).toBe(grid);
    expect(screen.queryByRole("group", { name: /Default language/ })).not.toBeInTheDocument();
  });

  it("shows the default language on its own tab with the honest note, and saves only the language", async () => {
    const user = userEvent.setup();
    regional.settings.mockResolvedValue({ result: { defaultCountryCode: "IT", defaultIanaTimeZoneId: "Europe/Rome", defaultLanguageCode: "en", defaultDateFormatPresetKey: "iso-24h", defaultNumberFormatPresetKey: "en-ca", organizationSettingRevision: 4, isSystemDefault: false, catalogVersion: "t", headRevisions: { ORGANIZATION_DEFAULTS: 21 } } });
    regional.updateSettings.mockResolvedValue({ result: { defaultCountryCode: "IT", defaultIanaTimeZoneId: "Europe/Rome", defaultLanguageCode: "en", defaultDateFormatPresetKey: "iso-24h", defaultNumberFormatPresetKey: "en-ca", organizationSettingRevision: 5, isSystemDefault: false, catalogVersion: "t" } });
    renderCard("language");
    expect(await screen.findByRole("region", { name: "Default language" })).toBeInTheDocument();
    expect(screen.getByRole("group", { name: "Default language" })).toBeInTheDocument();
    expect(screen.queryByRole("combobox", { name: /Default country/ })).not.toBeInTheDocument();
    expect(screen.queryByRole("region", { name: "Preview" })).not.toBeInTheDocument();
    expect(screen.getByText(/English and French are available, and any other language shows the application in English/)).toBeInTheDocument();
    expect(screen.getByText(/never translated\./)).toBeInTheDocument();
    await user.click(screen.getByRole("button", { name: "Save default language" }));
    await waitFor(() => expect(regional.updateSettings).toHaveBeenCalled());
    // The regional values are sent exactly as last saved, with the revision that was read.
    expect(regional.updateSettings).toHaveBeenCalledWith({ defaultCountryCode: "IT", defaultIanaTimeZoneId: "Europe/Rome", defaultLanguageCode: "en", defaultDateFormatPresetKey: "iso-24h", defaultNumberFormatPresetKey: "en-ca", expectedHeadRevisions: { ORGANIZATION_DEFAULTS: 21 } }, 21);
    expect(await screen.findByText("Default language saved")).toBeInTheDocument();
  });

  it("saves the five values with the ORGANIZATION_DEFAULTS head revision as If-Match; the reason is optional (C14b m11)", async () => {
    const user = userEvent.setup();
    regional.updateSettings.mockResolvedValue({ result: { defaultCountryCode: "CA", defaultIanaTimeZoneId: "America/Toronto", defaultLanguageCode: "en", defaultDateFormatPresetKey: "iso-24h", defaultNumberFormatPresetKey: "en-ca", organizationSettingRevision: 1, isSystemDefault: false, catalogVersion: "t" } });
    renderCard();
    const save = await screen.findByRole("button", { name: "Save regional defaults" });
    expect(screen.getByRole("textbox", { name: /Reason for the change \(optional\)/ })).not.toBeRequired();
    expect(save).toBeEnabled();
    await user.click(save);
    await waitFor(() => expect(regional.updateSettings).toHaveBeenCalled());
    expect(regional.updateSettings).toHaveBeenCalledWith(
      { defaultCountryCode: "CA", defaultIanaTimeZoneId: "America/Toronto", defaultLanguageCode: "en", defaultDateFormatPresetKey: "iso-24h", defaultNumberFormatPresetKey: "en-ca", expectedHeadRevisions: { ORGANIZATION_DEFAULTS: 7 } },
      7,
    );
    expect(await screen.findByText("Regional defaults saved")).toBeInTheDocument();
  });

  it("blocks the save with a message when the defaults head revision is unverified, never sending the settings revision", async () => {
    regional.settings.mockResolvedValue({ result: { defaultCountryCode: "CA", defaultIanaTimeZoneId: "America/Toronto", defaultLanguageCode: "en", defaultDateFormatPresetKey: "iso-24h", defaultNumberFormatPresetKey: "en-ca", organizationSettingRevision: 3, isSystemDefault: false, catalogVersion: "t" } });
    renderCard();
    expect(await screen.findByText("Cannot save yet")).toBeInTheDocument();
    expect(await screen.findByRole("button", { name: "Save regional defaults" })).toBeDisabled();
    expect(regional.updateSettings).not.toHaveBeenCalled();
  });

  it("is read only without the owner capability", async () => {
    capabilities = ["security.administer"];
    renderCard();
    expect(await screen.findByText("Only an organization owner can change the regional defaults.")).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Save regional defaults" })).not.toBeInTheDocument();
    expect(screen.getByRole("combobox", { name: /Default country/ })).toBeDisabled();
  });

  it("offers real countries only: Europe is a region, so its countries are labelled and there is no Europe choice", async () => {
    renderCard();
    await screen.findByRole("combobox", { name: /Default country/ });
    expect(screen.queryByRole("option", { name: "Europe" })).not.toBeInTheDocument();
  });
});
