import { resetLanguageSource, setLanguageSource } from "@enterpriseforms/i18n";
import { ToastProvider } from "@enterpriseforms/ui";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, describe, expect, it, vi } from "vitest";

const preferencesApi = { get: vi.fn(), update: vi.fn() };
const applyPreferences = vi.fn();

vi.mock("@enterpriseforms/app-runtime", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@enterpriseforms/app-runtime")>()),
  useApi: () => ({ preferences: preferencesApi }),
  useSession: () => ({ applyPreferences }),
}));
vi.mock("@tanstack/react-router", () => ({ Link: ({ to, children }: { to: string; children: React.ReactNode }) => <a href={to}>{children}</a> }));

const { TextSizePreferencePage } = await import("./PreferencesPage");

afterEach(() => {
  resetLanguageSource();
  vi.clearAllMocks();
});

function renderPage() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <TextSizePreferencePage />
    </QueryClientProvider>,
    { wrapper: ToastProvider },
  );
}

describe("TextSizePreferencePage", () => {
  it("shows the text size choice in English", async () => {
    preferencesApi.get.mockResolvedValue({ result: { textScalePreferenceMode: "OrganizationDefault", explicitTextScalePercent: null, effectiveTextScalePercent: 125 } });
    renderPage();
    expect(await screen.findByRole("heading", { level: 1, name: "Text size" })).toBeInTheDocument();
    expect(await screen.findByRole("combobox", { name: "Text size preference" })).toHaveTextContent("Use organization default (125%)");
    expect(screen.getByText("Currently effective: 125%")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Save preference" })).toBeInTheDocument();
  });

  it("renders the page in French with French percent spacing", async () => {
    setLanguageSource({ getLanguage: () => "fr", subscribe: () => () => undefined });
    preferencesApi.get.mockResolvedValue({ result: { textScalePreferenceMode: "OrganizationDefault", explicitTextScalePercent: null, effectiveTextScalePercent: 112.5 } });
    renderPage();
    expect(await screen.findByRole("heading", { level: 1, name: "Taille du texte" })).toBeInTheDocument();
    expect(await screen.findByRole("combobox", { name: "Préférence de taille du texte" })).toHaveTextContent(/^Utiliser la valeur par défaut de l'organisation \(112\.5\s%\)$/);
    expect(screen.getByText((_, element) => element?.tagName === "P" && element.textContent === "Valeur en vigueur : 112.5 %")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Enregistrer la préférence" })).toBeInTheDocument();
    expect(screen.getByRole("navigation", { name: "Utilisateur" })).toBeInTheDocument();
  });

  // UX modernization P1 (G7, standard section 11): the post-save confirmation is a toast in the shell's single polite status region.
  it("confirms a successful save with one toast, applies the size", async () => {
    const user = userEvent.setup();
    preferencesApi.get.mockResolvedValue({ result: { textScalePreferenceMode: "OrganizationDefault", explicitTextScalePercent: null, effectiveTextScalePercent: 125 } });
    preferencesApi.update.mockResolvedValue({ result: { textScalePreferenceMode: "OrganizationDefault", explicitTextScalePercent: null, effectiveTextScalePercent: 125 } });
    renderPage();
    const notifications = screen.getByRole("status", { name: "Notifications" });
    expect(notifications).toBeEmptyDOMElement();
    const save = await screen.findByRole("button", { name: "Save preference" });
    await user.click(save);
    expect(await within(notifications).findByText("Preference saved and applied")).toBeInTheDocument();
    expect(within(notifications).getAllByText("Preference saved and applied")).toHaveLength(1);
    expect(within(notifications).getByRole("button", { name: "Dismiss notification" })).toBeInTheDocument();
    expect(preferencesApi.update).toHaveBeenCalledWith({ textScalePreferenceMode: "OrganizationDefault", explicitTextScalePercent: null });
    expect(applyPreferences).toHaveBeenCalledWith(125);
    // jsdom only: in a real browser the busy Button is disabled during the request and focus drops to body (lane record section 5).
    expect(save).toHaveFocus();
    // No inline success message remains on the page.
    expect(screen.getAllByText("Preference saved and applied")).toHaveLength(1);
  });

  it("never toasts an error: a failed save stays in place as an error panel", async () => {
    const user = userEvent.setup();
    preferencesApi.get.mockResolvedValue({ result: { textScalePreferenceMode: "OrganizationDefault", explicitTextScalePercent: null, effectiveTextScalePercent: 125 } });
    preferencesApi.update.mockRejectedValue(new Error("stale"));
    renderPage();
    await user.click(await screen.findByRole("button", { name: "Save preference" }));
    await waitFor(() => expect(preferencesApi.update).toHaveBeenCalled());
    expect(await screen.findByRole("alert")).toBeInTheDocument();
    expect(screen.getByRole("status", { name: "Notifications" })).toBeEmptyDOMElement();
    expect(screen.queryByText("Preference saved and applied")).not.toBeInTheDocument();
    expect(applyPreferences).not.toHaveBeenCalled();
  });
});
