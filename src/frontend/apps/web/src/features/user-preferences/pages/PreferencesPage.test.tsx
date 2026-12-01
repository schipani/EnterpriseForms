import { resetLanguageSource, setLanguageSource } from "@enterpriseforms/i18n";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";

const preferencesApi = { get: vi.fn(), update: vi.fn() };

vi.mock("@enterpriseforms/app-runtime", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@enterpriseforms/app-runtime")>()),
  useApi: () => ({ preferences: preferencesApi }),
  useSession: () => ({ applyPreferences: vi.fn() }),
}));
vi.mock("@tanstack/react-router", () => ({ Link: ({ to, children }: { to: string; children: React.ReactNode }) => <a href={to}>{children}</a> }));

const { TextSizePreferencePage } = await import("./PreferencesPage");

afterEach(() => resetLanguageSource());

function renderPage() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <TextSizePreferencePage />
    </QueryClientProvider>,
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
});
