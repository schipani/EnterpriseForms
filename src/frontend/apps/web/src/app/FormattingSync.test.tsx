import { getRenderedLanguage, preferencesChannelName, resetLanguageSource, setLanguageSource } from "@enterpriseforms/i18n";
import { FALLBACK_SETTINGS, formattingLanguageSource, getActiveFormatter, setActiveFormatting } from "@enterpriseforms/ui";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { act, render, waitFor } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

const ORG_A = "0199a2b3-c4d5-7e6f-8123-456789abcdef";
const ORG_B = "0199a2b3-c4d5-7e6f-8123-456789abcdf0";

type Prefs = { languagePreferenceMode: string; languageCode: string | null; preferenceRevision: number; defaultLanguageCode: string; organizationSettingRevision: number };
const serverPrefs: Record<string, Prefs> = {};
let session: { status: string; session: { organizationId: string } | null } = { status: "anonymous", session: null };

function preferencesResponse(p: Prefs) {
  return {
    timeZonePreferenceMode: "OrganizationDefault",
    ianaTimeZoneId: null,
    dateFormatPreferenceMode: "OrganizationDefault",
    dateFormatPresetKey: null,
    numberFormatPreferenceMode: "OrganizationDefault",
    numberFormatPresetKey: null,
    languagePreferenceMode: p.languagePreferenceMode,
    languageCode: p.languageCode,
    preferenceRevision: p.preferenceRevision,
    organizationDefaults: {
      defaultCountryCode: "CA",
      defaultIanaTimeZoneId: "America/Toronto",
      defaultLanguageCode: p.defaultLanguageCode,
      defaultDateFormatPresetKey: "iso-24h",
      defaultNumberFormatPresetKey: "en-ca",
      organizationSettingRevision: p.organizationSettingRevision,
      isSystemDefault: false,
      catalogVersion: "2026.11.1",
    },
  };
}

const preferencesCall = vi.fn(() => Promise.resolve({ result: preferencesResponse(serverPrefs[session.session!.organizationId]!) }));
vi.mock("@enterpriseforms/app-runtime", () => ({
  useApi: () => ({
    regional: {
      preferences: preferencesCall,
      dateFormats: () => Promise.resolve({ result: { presets: [{ dateFormatPresetKey: "iso-24h", intlLocaleTag: "en-CA", monthStyle: "2-digit", hourCycle: "h23" }] } }),
      numberFormats: () => Promise.resolve({ result: { presets: [{ numberFormatPresetKey: "en-ca", intlLocaleTag: "en-CA" }] } }),
    },
  }),
  useSession: () => session,
}));

const { FormattingSync, REGIONAL_PREFERENCES_KEY } = await import("./FormattingSync");

class FakeBroadcastChannel {
  static open: FakeBroadcastChannel[] = [];
  private readonly listeners = new Set<(event: MessageEvent) => void>();
  constructor(readonly name: string) {
    FakeBroadcastChannel.open.push(this);
  }
  addEventListener(_t: string, l: (event: MessageEvent) => void) {
    this.listeners.add(l);
  }
  removeEventListener(_t: string, l: (event: MessageEvent) => void) {
    this.listeners.delete(l);
  }
  postMessage(data: unknown) {
    for (const other of FakeBroadcastChannel.open) if (other !== this && other.name === this.name) for (const l of other.listeners) l({ data } as MessageEvent);
  }
  close() {
    FakeBroadcastChannel.open = FakeBroadcastChannel.open.filter((c) => c !== this);
  }
}

function mount(client: QueryClient) {
  return render(
    <QueryClientProvider client={client}>
      <FormattingSync />
    </QueryClientProvider>,
  );
}

beforeEach(() => {
  FakeBroadcastChannel.open = [];
  vi.stubGlobal("BroadcastChannel", FakeBroadcastChannel);
  vi.stubGlobal("navigator", { ...navigator, languages: ["en-CA"], language: "en-CA" });
  serverPrefs[ORG_A] = { languagePreferenceMode: "OrganizationDefault", languageCode: null, preferenceRevision: 1, defaultLanguageCode: "fr", organizationSettingRevision: 1 };
  serverPrefs[ORG_B] = { languagePreferenceMode: "OrganizationDefault", languageCode: null, preferenceRevision: 1, defaultLanguageCode: "en", organizationSettingRevision: 1 };
  session = { status: "anonymous", session: null };
  preferencesCall.mockClear();
  setLanguageSource(formattingLanguageSource);
  setActiveFormatting(FALLBACK_SETTINGS);
});
afterEach(() => {
  vi.unstubAllGlobals();
  resetLanguageSource();
});

describe("FormattingSync", () => {
  it("pre-sign-in follows the browser: French browser renders French, a browser with no supported language renders English", () => {
    vi.stubGlobal("navigator", { ...navigator, languages: ["fr-CA"], language: "fr-CA" });
    const client = new QueryClient();
    const view = mount(client);
    expect(getRenderedLanguage()).toBe("fr");
    expect(document.documentElement.lang).toBe("fr");
    view.unmount();
    vi.stubGlobal("navigator", { ...navigator, languages: [], language: "" });
    mount(client);
    expect(getRenderedLanguage()).toBe("en");
    expect(document.documentElement.lang).toBe("en");
  });

  it("re-resolves for the active organization: each organization's default, no stale preferences, explicit choice kept (AC-C14-25)", async () => {
    const client = new QueryClient();
    session = { status: "authenticated", session: { organizationId: ORG_A } };
    const view = mount(client);
    await waitFor(() => expect(getRenderedLanguage()).toBe("fr"));
    expect(document.documentElement.lang).toBe("fr");
    expect(getActiveFormatter().longDate("2026-11-30T15:00:00Z")).toBe("lundi 30 novembre 2026");

    // Sign in to organization B (the session provider clears the query cache on an organization change).
    session = { status: "authenticated", session: { organizationId: ORG_B } };
    act(() => client.clear());
    view.rerender(
      <QueryClientProvider client={client}>
        <FormattingSync />
      </QueryClientProvider>,
    );
    await waitFor(() => expect(preferencesCall).toHaveBeenCalledTimes(2));
    await waitFor(() => expect(getRenderedLanguage()).toBe("en"));
    expect(document.documentElement.lang).toBe("en");

    // An explicit French choice in organization B is not overwritten by B's English default.
    serverPrefs[ORG_B] = { ...serverPrefs[ORG_B]!, languagePreferenceMode: "Explicit", languageCode: "fr", preferenceRevision: 2 };
    await act(() => client.invalidateQueries({ queryKey: REGIONAL_PREFERENCES_KEY }));
    await waitFor(() => expect(getRenderedLanguage()).toBe("fr"));
  });

  it("refetches when another tab of the same organization announces a newer revision, and ignores other organizations", async () => {
    const client = new QueryClient();
    session = { status: "authenticated", session: { organizationId: ORG_A } };
    mount(client);
    await waitFor(() => expect(getRenderedLanguage()).toBe("fr"));
    const calls = preferencesCall.mock.calls.length;

    // Another organization's tab: never reaches this tab.
    act(() => new FakeBroadcastChannel(preferencesChannelName(ORG_B)).postMessage({ kind: "preferences-changed", organizationId: ORG_B, revision: "9.9" }));
    expect(preferencesCall.mock.calls.length).toBe(calls);

    // The user switches to English in another tab of organization A.
    serverPrefs[ORG_A] = { ...serverPrefs[ORG_A]!, languagePreferenceMode: "Explicit", languageCode: "en", preferenceRevision: 2 };
    const otherTab = new FakeBroadcastChannel(preferencesChannelName(ORG_A));
    const heard: unknown[] = [];
    otherTab.addEventListener("message", (event) => heard.push(event.data));
    act(() => otherTab.postMessage({ kind: "preferences-changed", organizationId: ORG_A, revision: "2.1" }));
    await waitFor(() => expect(getRenderedLanguage()).toBe("en"));
    expect(preferencesCall.mock.calls.length).toBe(calls + 1);
    // This tab then announces the revision it now holds.
    await waitFor(() => expect(heard).toContainEqual({ kind: "preferences-changed", organizationId: ORG_A, revision: "2.1" }));
  });
});
