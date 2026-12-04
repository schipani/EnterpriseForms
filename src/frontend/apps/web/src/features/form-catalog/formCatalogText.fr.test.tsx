import { resetLanguageSource, setLanguageSource } from "@enterpriseforms/i18n";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render, screen } from "@testing-library/react";
import type { ReactNode } from "react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { languageChoicesFrom } from "./components/SourceLanguageSelect";

/** Phase C14: the form catalog renders in French, with translated form names; the source-language picker lists the ten languages. */

const forms = [
  {
    formDefinitionId: "f1",
    formDefinitionName: "Case intake",
    formDefinitionDescription: "",
    lifecycleStatus: "Active",
    currentVersionNumber: 2,
    currentFormVersionId: "v2",
    hasDraft: true,
    canDesign: true,
    canCreateRecord: true,
    modifiedOn: "2026-11-30T12:00:00Z",
    formDefinitionRevision: 3,
    versionBehavior: "Latest",
    formNameSourceLanguage: "en",
    formNameTranslations: { fr: { formDefinitionName: "Accueil des dossiers", formDefinitionDescription: null } },
  },
];

const api = { forms: { list: vi.fn(async () => ({ result: forms })) }, regional: { languages: vi.fn(async () => ({ result: { catalogVersion: "1", languages: [] } })) } };

vi.mock("@enterpriseforms/app-runtime", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@enterpriseforms/app-runtime")>()),
  useApi: () => api,
  useSession: () => ({ hasCapability: () => true }),
  // Phase C16: the archived-forms list and archive/unarchive go through the request coordinator (not used while archived forms are hidden).
  useRuntime: () => ({ coordinator: { execute: vi.fn() } }),
}));

vi.mock("@tanstack/react-router", () => ({
  Link: ({ children }: { children: ReactNode }) => <span>{children}</span>,
  useNavigate: () => vi.fn(),
}));

const { FormsPage } = await import("./pages/FormsPage");

afterEach(() => resetLanguageSource());

describe("form catalog in French", () => {
  it("renders the interface in French and the form name in its French translation", async () => {
    setLanguageSource({ getLanguage: () => "fr", subscribe: () => () => undefined });
    const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    render(
      <QueryClientProvider client={client}>
        <FormsPage />
      </QueryClientProvider>,
    );
    expect(screen.getByRole("heading", { name: "Formulaires" })).toBeInTheDocument();
    const name = await screen.findAllByText("Accueil des dossiers");
    expect(name[0]!.closest("bdi")).toHaveAttribute("lang", "fr");
    expect(screen.getByText("Brouillon en attente")).toBeInTheDocument();
    expect(screen.queryByText("Draft pending")).not.toBeInTheDocument();
  });
});

describe("form source language choices", () => {
  it("lists the ten languages in catalog sort order with their native names", () => {
    const catalog = ["en", "fr", "es", "it", "zh-Hans", "de", "pt", "ar", "hi", "ru"].map((code, index) => ({ languageCode: code, nativeLanguageName: `native-${code}`, displaySortOrder: (10 - index) * 10 }));
    const choices = languageChoicesFrom(catalog);
    expect(choices.map((choice) => choice.code)).toEqual(["ru", "hi", "ar", "pt", "de", "zh-Hans", "it", "es", "fr", "en"]);
    expect(choices[0]!.nativeName).toBe("native-ru");
  });

  it("falls back to the ten codes in the supported order while the catalog is unavailable", () => {
    expect(languageChoicesFrom(undefined).map((choice) => choice.code)).toEqual(["en", "fr", "es", "it", "zh-Hans", "de", "pt", "ar", "hi", "ru"]);
  });
});
