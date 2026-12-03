import type { RecordProjectionResponse } from "@enterpriseforms/api-client";
import { createFormText, offeredFormLanguages, type FormLayout, type RelatedElement } from "@enterpriseforms/form-renderer";
import { resetLanguageSource, setLanguageSource } from "@enterpriseforms/i18n";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render, screen } from "@testing-library/react";
import type { ReactNode } from "react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

/**
 * Phase C14 AC-C14-10 (vitest part): the §4F chain — display language → base/regional match → `en` → the source text — applies per
 * text to RELATED-FORM LIST labels and to HISTORICAL versions (a record shown with the older version it was created with, version
 * behaviour Historical). Each text is marked with the `lang`/`dir` of the language actually shown; a Spanish-source list label with
 * only an English translation, viewed by a French-preferring user, shows English marked `lang="en"`. The labels are the shown
 * version's frozen texts, never today's relationship name or another version's translations.
 */

const RECORD = "0199a2b3-c4d5-7e6f-8123-456789abc501";
const PARENT_FORM = "0199a2b3-c4d5-7e6f-8123-456789abc502";
const CHILD_FORM = "0199a2b3-c4d5-7e6f-8123-456789abc503";
const ADDRESSES = "0199a2b3-c4d5-7e6f-8123-456789abc504";
const CONTACTS = "0199a2b3-c4d5-7e6f-8123-456789abc505";
const NAME = "0199a2b3-c4d5-7e6f-8123-456789abc506";
const V1 = "0199a2b3-c4d5-7e6f-8123-456789abc511";

const list = (id: string, label: string, translations?: RelatedElement["translations"]): RelatedElement => ({ kind: "relatedFormList", formRelationshipDefinitionId: id, label, layout: { columnSpan: 4, startOnNewRow: true }, summaryFieldKeys: [], ...(translations ? { translations } : {}) });

/**
 * Version 1 of a Spanish-source form, frozen when the record was created: the section has a French title (so French is offered),
 * the address list has only an English translation, the contact list has French and Arabic.
 */
const historicalSpanish: FormLayout = {
  layoutSchemaVersion: 3,
  sourceLanguage: "es",
  title: "Expediente",
  sections: [
    {
      sectionKey: "main",
      title: "Persona",
      gridColumns: 4,
      translations: { fr: { title: { text: "Personne" } }, en: { title: { text: "Person" } } },
      elements: [
        { kind: "field", fieldDefinitionId: NAME, control: "text", label: "Nombre", required: false, layout: { columnSpan: 4, startOnNewRow: false } },
        list(ADDRESSES, "Direcciones", { en: { label: { text: "Addresses" } } }),
        list(CONTACTS, "Contactos", { fr: { label: { text: "Personnes-ressources" } }, ar: { label: { text: "جهات الاتصال" } } }),
      ],
    },
  ],
};

/** The same version without any French text: French is not offered, so the display language is English (I-C14-7). */
const historicalSpanishNoFrench: FormLayout = {
  ...historicalSpanish,
  sections: [{ ...historicalSpanish.sections[0]!, translations: { en: { title: { text: "Person" } } }, elements: [historicalSpanish.sections[0]!.elements[0]!, list(ADDRESSES, "Direcciones", { en: { label: { text: "Addresses" } } })] }],
};

/** A pre-C14 (schema v2) version: no source language, no translations; its texts are English source texts. */
const historicalV2: FormLayout = { layoutSchemaVersion: 2, title: "Case", sections: [{ sectionKey: "main", title: "Case", gridColumns: 4, elements: [list(ADDRESSES, "Addresses (v2)")] }] };

const relationship = (id: string, name: string) => ({ formRelationshipDefinitionId: id, parentFormDefinitionId: PARENT_FORM, childFormDefinitionId: CHILD_FORM, childFormDefinitionName: "Dirección", relationshipDefinitionKey: id === ADDRESSES ? "addresses" : "contacts", relationshipDisplayName: name, minimumChildCount: 0, maximumChildCount: 10, lifecycleStatus: "Active", childFormNameSourceLanguage: "es", childFormNameTranslations: null });

function projection(layout: FormLayout): RecordProjectionResponse {
  return {
    formDefinitionName: "Expediente",
    formNameSourceLanguage: "es",
    versionBehavior: "Historical",
    layoutPurpose: "View",
    createdFormVersionNumber: 1,
    layoutVersion: { formVersionId: V1, versionNumber: 1, layoutJson: JSON.stringify(layout) },
    editLayoutVersionId: V1,
    editLayoutVersionNumber: 1,
    fields: [{ fieldDefinitionId: NAME, fieldKey: "nombre", fieldDisplayName: "Nombre", fieldDataType: "String", fieldProtectionMode: "Standard", groupDefinitionId: null, options: [] }],
    record: { formRecordId: RECORD, recordStatus: "Draft", contentRevision: 2, integrityStatus: "Verified", values: [{ fieldKey: "nombre", stringValue: "Zoë", formRecordGroupId: null }], groups: [] },
    // Today's relationship catalog names: never shown where the version's frozen label exists.
    relationships: [relationship(ADDRESSES, "Address list (today)"), relationship(CONTACTS, "Contact list (today)")],
    documents: [],
    permissions: { isCompleteProjection: true, canEdit: false, canManageAccess: true, canTransferOwnership: false },
    lifecycle: { status: "Draft", contentEditable: true },
    parentFormRecordId: null,
    formRelationshipDefinitionId: null,
    eTag: '"2"',
  } as unknown as RecordProjectionResponse;
}

let current = projection(historicalSpanish);
let search: { tab?: string; formLang?: string } = {};
const api = {
  records: { projection: vi.fn(async () => ({ result: current })) },
  related: { list: vi.fn(async (_parent: string, relationshipId: string) => ({ result: { relationship: relationship(relationshipId, "x"), items: [], authorizationRevision: 1 } })) },
};

vi.mock("@enterpriseforms/app-runtime", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@enterpriseforms/app-runtime")>()),
  useApi: () => api,
  useSession: () => ({ session: null, hasCapability: () => false }),
}));
// Phase C15: the passphrase status badge reads the record security state; it has its own tests in the sharing feature.
vi.mock("../../sharing/components/RecordChallengeGate", () => ({ RecordChallengeStatus: () => null, RecordChallengeErrorInterceptor: () => null, RecordLockedPanel: () => null }));
vi.mock("@tanstack/react-router", () => ({
  Link: ({ children, to }: { children: ReactNode; to: string }) => <a href={to}>{children}</a>,
  useNavigate: () => vi.fn(),
  useParams: () => ({ formRecordId: RECORD }),
  useSearch: () => search,
}));

const { RecordPage } = await import("./RecordPage");

const preference = (language: string) => setLanguageSource({ getLanguage: () => language, subscribe: () => () => undefined });

function renderPage() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <RecordPage />
    </QueryClientProvider>,
  );
}

/** The language (`lang`) and direction (`dir`) that apply to the element showing exactly `text`. */
async function marking(text: string): Promise<{ lang: string | null; dir: string | null }> {
  const element = (await screen.findAllByText(text, { exact: true }))[0]!;
  return { lang: element.closest("[lang]")?.getAttribute("lang") ?? null, dir: element.closest("[dir]")?.getAttribute("dir") ?? null };
}

beforeEach(() => {
  vi.clearAllMocks();
  current = projection(historicalSpanish);
  search = {};
});
afterEach(() => resetLanguageSource());

describe("§4F chain on related-form list labels (resolver)", () => {
  it("display language, then base/regional match, then en, then the source text, each marked with its own language", () => {
    const [, addresses, contacts] = historicalSpanish.sections[0]!.elements as [unknown, RelatedElement, RelatedElement];
    expect(createFormText(historicalSpanish, "fr").label(contacts)).toMatchObject({ text: "Personnes-ressources", lang: "fr", dir: "ltr", fallback: false });
    expect(createFormText(historicalSpanish, "ar").label(contacts)).toMatchObject({ text: "جهات الاتصال", lang: "ar", dir: "rtl", fallback: false });
    // No French: English (marked en, a fallback); no English either: the Spanish source text.
    expect(createFormText(historicalSpanish, "fr").label(addresses)).toEqual({ text: "Addresses", lang: "en", dir: "ltr", fallback: true });
    expect(createFormText(historicalSpanish, "de").label(contacts)).toEqual({ text: "Contactos", lang: "es", dir: "ltr", fallback: true });
    expect(createFormText(historicalSpanish, "es").label(addresses)).toMatchObject({ text: "Direcciones", lang: "es", fallback: false });
    // A base/regional match: a translation in zh-Hans serves a zh viewer.
    const zh: FormLayout = { ...historicalSpanish, sections: [{ ...historicalSpanish.sections[0]!, elements: [list(ADDRESSES, "Direcciones", { "zh-Hans": { label: { text: "地址" } }, en: { label: { text: "Addresses" } } })] }] };
    expect(createFormText(zh, "zh").label(zh.sections[0]!.elements[0]!)).toMatchObject({ text: "地址", lang: "zh-Hans", fallback: false });
  });

  it("related-list translations count for the offered languages; a v2 version offers only its source language", () => {
    expect(offeredFormLanguages(historicalSpanish)).toEqual(["en", "fr", "es", "ar"]);
    expect(offeredFormLanguages(historicalSpanishNoFrench)).toEqual(["en", "es"]);
    expect(offeredFormLanguages(historicalV2)).toEqual(["en"]);
  });
});

describe("record shown with its historical version (Historical behaviour)", () => {
  it("French viewer, French offered: the list labels follow the chain per text, on the Details pointer and on the Related tab", async () => {
    preference("fr");
    const view = renderPage();
    const region = await waitForRegion(view.container);
    expect(region).toHaveAttribute("lang", "fr");
    // The version's frozen texts: the French section title, the English fallback for the address list, French for the contacts.
    expect(await marking("Personne")).toEqual({ lang: "fr", dir: "ltr" });
    expect(await marking("Addresses")).toEqual({ lang: "en", dir: "ltr" });
    expect(await marking("Personnes-ressources")).toEqual({ lang: "fr", dir: "ltr" });
    expect(view.container.textContent).not.toContain("Address list (today)");
    expect(view.container.textContent).not.toContain("Direcciones");

    // The Related tab: each list's title is the same chain result, bidi-isolated with the language actually shown.
    view.unmount();
    search = { tab: "related" };
    renderPage();
    const addresses = (await screen.findAllByText("Addresses", { exact: true }))[0]!;
    expect(addresses.tagName).toBe("BDI");
    expect(addresses).toHaveAttribute("lang", "en");
    expect(addresses).toHaveAttribute("dir", "ltr");
    const contacts = (await screen.findAllByText("Personnes-ressources", { exact: true }))[0]!;
    expect(contacts).toHaveAttribute("lang", "fr");
    expect(screen.queryByText(/Address list \(today\)|Contact list \(today\)/)).toBeNull();
  });

  it("Arabic chosen in the address (formLang=ar): right-to-left region, Arabic contacts label, the address list falls back to English marked en", async () => {
    preference("fr");
    search = { formLang: "ar" };
    const view = renderPage();
    const region = await waitForRegion(view.container);
    expect(region).toHaveAttribute("lang", "ar");
    expect(region).toHaveAttribute("dir", "rtl");
    expect(await marking("جهات الاتصال")).toEqual({ lang: "ar", dir: "rtl" });
    expect(await marking("Addresses")).toEqual({ lang: "en", dir: "ltr" });
  });

  it("a Spanish-source version with only English, viewed by a French-preferring user, shows English marked lang=en (AC-C14-10)", async () => {
    preference("fr");
    current = projection(historicalSpanishNoFrench);
    search = { tab: "related" };
    renderPage();
    const addresses = (await screen.findAllByText("Addresses", { exact: true }))[0]!;
    expect(addresses).toHaveAttribute("lang", "en");
    expect(screen.queryByText("Direcciones")).toBeNull();
    // And on Details: the region is English (French not offered), the label is English.
    search = {};
    const view = renderPage();
    const region = await waitForRegion(view.container);
    expect(region).toHaveAttribute("lang", "en");
  });

  it("a pre-C14 (v2) historical version renders its source texts, marked English, under a French preference", async () => {
    preference("fr");
    current = projection(historicalV2);
    search = { tab: "related" };
    renderPage();
    const label = (await screen.findAllByText("Addresses (v2)", { exact: true }))[0]!;
    expect(label).toHaveAttribute("lang", "en");
    expect(screen.queryByText("Address list (today)")).toBeNull();
  });
});

async function waitForRegion(container: HTMLElement): Promise<HTMLElement> {
  await screen.findAllByText("Zoë");
  const region = container.querySelector<HTMLElement>("[data-form-language]");
  expect(region).not.toBeNull();
  return region!;
}
