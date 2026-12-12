import { resetLanguageSource, setLanguageSource } from "@enterpriseforms/i18n";
import { FALLBACK_SETTINGS, ToastProvider, formattingLanguageSource, resolveFormatting, setActiveFormatting } from "@enterpriseforms/ui";
import { QueryClient, QueryClientProvider, useQuery } from "@tanstack/react-query";
import { render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { useLayoutEffect } from "react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

const regional = {
  preferences: vi.fn(),
  updatePreferences: vi.fn(),
  timeZones: vi.fn(),
  languages: vi.fn(),
  dateFormats: vi.fn(),
  numberFormats: vi.fn(),
};

vi.mock("@enterpriseforms/app-runtime", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@enterpriseforms/app-runtime")>()),
  useApi: () => ({ regional }),
}));
vi.mock("@tanstack/react-router", () => ({ Link: ({ to, children, className }: { to: string; children: React.ReactNode; className?: string }) => <a href={to} className={className}>{children}</a> }));

const { RegionalPreferencesCard } = await import("./RegionalPreferencesCard");
const { UserLayout } = await import("./UserLayout");

const fixed = (language: string) => ({ getLanguage: () => language, subscribe: () => () => undefined });

const organizationDefaults = { defaultCountryCode: "CA", defaultIanaTimeZoneId: "America/Winnipeg", defaultLanguageCode: "en", defaultDateFormatPresetKey: "iso-24h", defaultNumberFormatPresetKey: "en-ca", organizationSettingRevision: 3, isSystemDefault: false, catalogVersion: "t" };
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

// The ten catalog languages (RegionalCatalog 2026.11.1), deliberately delivered out of order: the picker follows displaySortOrder.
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
const NATIVE = ["English", "Français", "Español", "Italiano", "简体中文", "Deutsch", "Português", "العربية", "हिन्दी", "Русский"];

function client() {
  return new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } });
}

/** What the app shell's FormattingSync does with the cached preferences: the formatting store is the language source. */
function ShellFormatting() {
  const prefs = useQuery({ queryKey: ["regional-preferences"], queryFn: () => regional.preferences().then((r: { result: unknown }) => r.result) });
  const dates = useQuery({ queryKey: ["catalog", "date-formats"], queryFn: () => regional.dateFormats().then((r: { result: unknown }) => r.result) });
  const numbers = useQuery({ queryKey: ["catalog", "number-formats"], queryFn: () => regional.numberFormats().then((r: { result: unknown }) => r.result) });
  useLayoutEffect(() => {
    const p = prefs.data as ReturnType<typeof preferences> | undefined;
    const d = dates.data as { presets: never[] } | undefined;
    const n = numbers.data as { presets: never[] } | undefined;
    if (p && d && n) {
      setActiveFormatting(resolveFormatting({ preferences: p as never, organization: p.organizationDefaults, catalogs: { datePresets: d.presets, numberPresets: n.presets } }));
    }
  }, [prefs.data, dates.data, numbers.data]);
  return null;
}

beforeEach(() => {
  vi.clearAllMocks();
  regional.timeZones.mockResolvedValue({
    result: {
      catalogVersion: "t",
      organizationCountryCode: "CA",
      timeZones: [
        { ianaTimeZoneId: "America/Toronto", timeZoneDisplayName: "Eastern Time (Toronto)", countryCodes: ["CA"], timeZoneSortOrder: 1, contextPriority: 0 },
        { ianaTimeZoneId: "America/Winnipeg", timeZoneDisplayName: "Central Time (Winnipeg)", countryCodes: ["CA"], timeZoneSortOrder: 2, contextPriority: 0 },
      ],
    },
  });
  regional.languages.mockResolvedValue({ result: { catalogVersion: "t", languages: TEN } });
  regional.dateFormats.mockResolvedValue({ result: { catalogVersion: "t", presets: [{ dateFormatPresetKey: "iso-24h", presetDisplayName: "2026-11-03, 24-hour clock", intlLocaleTag: "en-CA", monthStyle: "2-digit", hourCycle: "h23", displaySortOrder: 1 }] } });
  regional.numberFormats.mockResolvedValue({ result: { catalogVersion: "t", presets: [{ numberFormatPresetKey: "en-ca", presetDisplayName: "1,234.56 (Canada, English)", intlLocaleTag: "en-CA", exampleText: "1,234.56", displaySortOrder: 1 }, { numberFormatPresetKey: "xx-new", presetDisplayName: "Server-only preset", intlLocaleTag: "en-CA", exampleText: "1", displaySortOrder: 9 }] } });
});

afterEach(() => {
  resetLanguageSource();
  setActiveFormatting(FALLBACK_SETTINGS);
});

describe("language picker (AC-C14-26)", () => {
  it("lists the ten languages in catalog sort order by native name, each with its own lang and dir", async () => {
    const user = userEvent.setup();
    regional.preferences.mockResolvedValue({ result: preferences({ languagePreferenceMode: "Explicit", languageCode: "es" }) });
    render(
      <QueryClientProvider client={client()}>
        <RegionalPreferencesCard area="language" />
      </QueryClientProvider>,
      { wrapper: ToastProvider },
    );
    const mine = await screen.findByRole("group", { name: "My language" });
    const radios = within(mine).getAllByRole("radio");
    expect(radios.map((r) => r.getAttribute("value"))).toEqual(ORDER);
    expect(within(mine).getByRole("radio", { checked: true })).toHaveAttribute("value", "es");
    const native = [...mine.querySelectorAll("label span[lang]")];
    expect(native.map((n) => n.textContent)).toEqual(NATIVE);
    expect(native.map((n) => n.getAttribute("lang"))).toEqual(ORDER);
    expect(native.map((n) => n.getAttribute("dir"))).toEqual(ORDER.map((code) => (code === "ar" ? "rtl" : "ltr")));
    // The interface-language name follows the native name only when it differs (outside the native span).
    expect(within(mine).getByRole("radio", { name: "Español (Spanish)" })).toBeInTheDocument();
    expect(within(mine).getByRole("radio", { name: "English" })).toBeInTheDocument();
    await user.click(within(mine).getByRole("radio", { name: /^Deutsch/ }));
    expect(within(mine).getByRole("radio", { checked: true })).toHaveAttribute("value", "de");
  });

  it("renders the three modes, the explanation and the native names in French; native names are never translated", async () => {
    setLanguageSource(fixed("fr"));
    regional.preferences.mockResolvedValue({ result: preferences({ languagePreferenceMode: "Explicit", languageCode: "fr" }) });
    render(
      <QueryClientProvider client={client()}>
        <RegionalPreferencesCard area="language" />
      </QueryClientProvider>,
      { wrapper: ToastProvider },
    );
    const group = await screen.findByRole("group", { name: "Langue" });
    expect(within(group).getByRole("radio", { name: /^Utiliser la valeur par défaut de l'organisation \(\s?English\s?\)$/ })).toBeInTheDocument();
    expect(within(group).getByRole("radio", { name: "Utiliser les paramètres du navigateur" })).toBeInTheDocument();
    expect(within(group).getByRole("radio", { name: "Faire mon propre choix", checked: true })).toBeInTheDocument();
    const mine = screen.getByRole("group", { name: "Ma langue" });
    expect([...mine.querySelectorAll("label span[lang]")].map((n) => n.textContent)).toEqual(NATIVE);
    expect(within(mine).getByRole("radio", { name: "Español (espagnol)" })).toBeInTheDocument();
    expect(within(mine).getByRole("radio", { name: "Français", checked: true })).toBeInTheDocument();
    expect(screen.getByText(/L'application est offerte en anglais et en français/)).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Enregistrer les préférences" })).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Rétablir les valeurs par défaut de l'organisation" })).toBeInTheDocument();
  });

  it("changes the interface language as soon as the language is saved (the formatting store is the language source)", async () => {
    const user = userEvent.setup();
    setLanguageSource(formattingLanguageSource);
    regional.preferences.mockResolvedValue({ result: preferences() });
    regional.updatePreferences.mockImplementation(async (request: Record<string, unknown>) => ({ result: preferences({ ...request, preferenceRevision: 5 }) }));
    render(
      <QueryClientProvider client={client()}>
        <ShellFormatting />
        <RegionalPreferencesCard area="language" />
      </QueryClientProvider>,
      { wrapper: ToastProvider },
    );
    await user.click(await screen.findByRole("radio", { name: "Choose my own" }));
    await user.click(within(screen.getByRole("group", { name: "My language" })).getByRole("radio", { name: /^Français/ }));
    await user.click(screen.getByRole("button", { name: "Save preferences" }));
    await waitFor(() => expect(regional.updatePreferences).toHaveBeenCalled());
    expect(regional.updatePreferences.mock.calls[0]![0]).toMatchObject({ languagePreferenceMode: "Explicit", languageCode: "fr" });
    expect(await screen.findByRole("button", { name: "Enregistrer les préférences" })).toBeInTheDocument();
    expect(within(screen.getByRole("status", { name: "Avis" })).getByText("Préférences enregistrées et appliquées")).toBeInTheDocument();
  });
});

describe("regional settings in French", () => {
  it("labels the modes, presets and time zones in French and keeps codes and IANA ids untranslated", async () => {
    setLanguageSource(fixed("fr"));
    regional.preferences.mockResolvedValue({ result: preferences({ numberFormatPreferenceMode: "Explicit", numberFormatPresetKey: "xx-new", timeZonePreferenceMode: "Explicit", ianaTimeZoneId: "America/Toronto" }) });
    render(
      <QueryClientProvider client={client()}>
        <RegionalPreferencesCard area="regional" />
      </QueryClientProvider>,
      { wrapper: ToastProvider },
    );
    const zones = await screen.findByRole("group", { name: "Fuseau horaire" });
    expect(within(zones).getByRole("radio", { name: /^Utiliser la valeur par défaut de l'organisation \(Heure du centre nord-américain · America\/Winnipeg\)$/ })).toBeInTheDocument();
    expect(within(zones).getByRole("radio", { name: /^Utiliser les paramètres du navigateur/ })).toBeInTheDocument();
    expect(within(zones).getByLabelText("Filtrer les fuseaux horaires")).toBeInTheDocument();
    expect(within(zones).getByRole("combobox", { name: "Mon fuseau horaire" })).toHaveTextContent("Heure de l’Est nord-américain · America/Toronto");
    const dates = screen.getByRole("group", { name: "Format de la date et de l'heure" });
    expect(within(dates).getByRole("radio", { name: "Utiliser la valeur par défaut de l'organisation (2026-11-03, horloge de 24 heures)" })).toBeInTheDocument();
    const numbers = screen.getByRole("group", { name: "Format des nombres" });
    // A preset the client catalog does not know keeps the server's name; known presets are named from the catalog.
    expect(within(numbers).getByRole("combobox", { name: "Mon format de nombres" })).toHaveTextContent("Server-only preset");
    expect(within(numbers).getByRole("radio", { name: "Utiliser la valeur par défaut de l'organisation (1,234.56 (Canada, anglais))" })).toBeInTheDocument();
    expect(screen.getByRole("region", { name: "Aperçu" })).toBeInTheDocument();
    expect(screen.getByRole("region", { name: "Paramètres régionaux" })).toBeInTheDocument();
  });

  it("renders the User navigation in French with ids that do not depend on the language", () => {
    setLanguageSource(fixed("fr"));
    render(
      <UserLayout title="Mon profil">
        <p>contenu</p>
      </UserLayout>,
    );
    const nav = screen.getByRole("navigation", { name: "Utilisateur" });
    expect(within(nav).getAllByRole("heading", { level: 2 }).map((h) => [h.textContent, h.id])).toEqual([
      ["Utilisateur", "user-nav-user"],
      ["Expérience et préférences", "user-nav-experience"],
    ]);
    expect(within(nav).getAllByRole("link").map((a) => a.textContent)).toEqual(["Mon profil", "Paramètres régionaux", "Langue", "Taille du texte"]);
  });
});
