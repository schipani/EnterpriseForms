import type { FieldDefinitionResponse, LayoutChangeDetailResponse } from "@enterpriseforms/api-client";
import { OperationError } from "@enterpriseforms/app-runtime";
import { parseLayout, sourceDigest, type FieldElement, type FormLayout } from "@enterpriseforms/form-renderer";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import type { ReactNode } from "react";
import { beforeAll, beforeEach, describe, expect, it, vi } from "vitest";

/** PG-036 (Phase C14, L-PG036): model, completeness, save with the draft revision and conflict handling, name translations, D9-9a. */

const api = { forms: { get: vi.fn(), saveDraft: vi.fn(), nameTranslations: vi.fn(), replaceNameTranslations: vi.fn() } };

vi.mock("@enterpriseforms/app-runtime", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@enterpriseforms/app-runtime")>()),
  useApi: () => api,
}));

vi.mock("@tanstack/react-router", () => ({
  Link: ({ children, to }: { children: ReactNode; to: string }) => <a href={to}>{children}</a>,
  useParams: () => ({ formDefinitionId: "form-1" }),
}));

const { TranslationsPage } = await import("./TranslationsPage");
const { completenessByLanguage, draftFromPublished, layoutToSave, translationRows, filterRows, snapshotOptionLabel, translationProblems } = await import("./translationModel");
const { nameTranslationProblems, nameTranslationsRequest } = await import("./FormNameTranslationsEditor");
const { TranslationDetail, TranslationCompletenessSummary } = await import("./translationAspects");

const NAME = "0199a2b3-c4d5-7e6f-8123-456789abcf01";
const STATUS = "0199a2b3-c4d5-7e6f-8123-456789abcf02";
const OPEN = "0199a2b3-c4d5-7e6f-8123-456789abcf11";
const OLD = "0199a2b3-c4d5-7e6f-8123-456789abcf12";

const fields = [
  { fieldDefinitionId: NAME, fieldKey: "given_name", fieldDisplayName: "Given name", fieldDescription: "", fieldDataType: "String", fieldClassification: "Internal", lifecycleStatus: "Available", options: [], fieldDefinitionRevision: 1, fieldProtectionMode: "Standard", protectionPolicyRevision: 1, optionSelectionMode: "Single" },
  { fieldDefinitionId: STATUS, fieldKey: "status", fieldDisplayName: "Status", fieldDescription: "", fieldDataType: "Option", fieldClassification: "Internal", lifecycleStatus: "Available", options: [{ fieldOptionId: OPEN, optionKey: "open", optionDisplayText: "Open <now>", optionSortOrder: 1, isActive: true }], fieldDefinitionRevision: 1, fieldProtectionMode: "Standard", protectionPolicyRevision: 1, optionSelectionMode: "Single" },
] as unknown as FieldDefinitionResponse[];

function draftLayout(): FormLayout {
  return {
    layoutSchemaVersion: 3,
    sourceLanguage: "en",
    title: "Intake",
    sections: [
      {
        sectionKey: "main",
        title: "Person",
        gridColumns: 4,
        elements: [
          { kind: "field", fieldDefinitionId: NAME, control: "text", label: "Given name", helpText: "As on the document", required: true, layout: { columnSpan: 2, startOnNewRow: false }, translations: { fr: { label: { text: "Prénom", sourceDigest: sourceDigest("Old name") } } } },
          { kind: "field", fieldDefinitionId: STATUS, control: "select", label: "Status", required: false, layout: { columnSpan: 2, startOnNewRow: false }, optionTranslations: { [OPEN]: { fr: { text: "Ouvert" } }, [OLD]: { fr: { text: "Ancien" } } } },
        ],
      },
    ],
  };
}

function detail(layout: FormLayout, canDesign = true, draftRevision = 4) {
  return {
    summary: { formDefinitionId: "form-1", formDefinitionName: "Intake", canDesign },
    fields,
    currentVersion: null,
    draft: { formDraftId: "d", basedOnFormVersionId: null, layoutSchemaVersion: 3, layoutJson: JSON.stringify(layout), draftRevision, updatedOn: "2026-12-01T00:00:00Z" },
    relationships: [],
  };
}

function renderPage() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <TranslationsPage />
    </QueryClientProvider>,
  );
}

const nameResponse = (revision: number) => ({ formDefinitionId: "form-1", nameSourceLanguage: "en", formDefinitionName: "Intake", formDefinitionDescription: "", sourceDigest: "0".repeat(64), nameTranslationsRevision: revision, translations: [{ languageCode: "fr", formDefinitionName: "Accueil", formDefinitionDescription: null, translationSourceDigest: "0".repeat(64), sourceChanged: true, sameAsSource: false, modifiedOn: "2026-12-01T00:00:00Z", modifiedByUserId: "u" }] });

beforeEach(() => {
  vi.clearAllMocks();
  api.forms.get.mockResolvedValue({ result: detail(draftLayout()) });
  api.forms.nameTranslations.mockResolvedValue({ result: nameResponse(3) });
});

describe("translation model", () => {
  it("lists rows with states, filters missing and source-changed texts, and reports completeness per language", () => {
    const rows = translationRows(draftLayout(), fields, "fr");
    expect(rows.map((row) => [row.text.kind, row.state])).toEqual([
      ["title", "missing"],
      ["sectionTitle", "missing"],
      ["label", "sourceChanged"],
      ["helpText", "missing"],
      ["label", "missing"],
      ["option", "unverified"],
    ]);
    expect(rows.find((row) => row.text.kind === "option")!.text.source).toBe("Open now");
    expect(filterRows(rows, "sourceChanged")).toHaveLength(1);
    expect(filterRows(rows, "missing")).toHaveLength(4);
    const fr = completenessByLanguage(draftLayout(), fields).find((entry) => entry.language === "fr")!;
    expect(fr).toMatchObject({ translated: 2, sourceChanged: 1, unverified: 1, total: 6 });
    // A translation without a source digest is its own state ("not reviewed"), filterable, and never counts as complete.
    expect(filterRows(rows, "unverified").map((row) => row.text.kind)).toEqual(["option"]);
    expect(completenessByLanguage(draftLayout(), fields).map((entry) => entry.language)).not.toContain("en");
    expect(snapshotOptionLabel("A<b>")).toBe("Ab");
  });

  it("saves canonical v3 without option translations of options that left the catalog; a published version becomes a draft", () => {
    const saved = layoutToSave(draftLayout(), fields);
    expect(Object.keys((saved.sections[0]!.elements[1] as FieldElement).optionTranslations!)).toEqual([OPEN]);
    const published = draftLayout();
    const status = published.sections[0]!.elements[1] as FieldElement;
    delete status.optionTranslations;
    status.options = [{ fieldOptionId: OPEN, optionKey: "open", label: "Open now", sortOrder: 1, isActive: true, translations: { fr: { text: "Ouvert" } } }];
    const asDraft = draftFromPublished(published).sections[0]!.elements[1] as FieldElement;
    expect(asDraft.optionTranslations).toEqual({ [OPEN]: { fr: { text: "Ouvert" } } });
    expect(asDraft.options![0]!.translations).toBeUndefined();
  });

  it("validates and builds the form-name replace request", () => {
    expect(nameTranslationProblems([{ languageCode: "fr", formDefinitionName: " ", formDefinitionDescription: "", sourceChanged: false, refreshSourceDigest: false }]).get("fr")).toEqual({ name: "empty" });
    expect(nameTranslationProblems([{ languageCode: "ar", formDefinitionName: "استمارة", formDefinitionDescription: "سطر\nسطر", sourceChanged: false, refreshSourceDigest: false }]).size).toBe(0);
    // R-BF-10: like the source name and description, a translation may contain angle brackets; the other rules are unchanged.
    expect(nameTranslationProblems([{ languageCode: "fr", formDefinitionName: "Accueil <b> & co", formDefinitionDescription: "<i>Ouvre</i>\nun dossier", sourceChanged: false, refreshSourceDigest: false }]).size).toBe(0);
    expect(nameTranslationProblems([{ languageCode: "fr", formDefinitionName: "Accueil <b>\u202E", formDefinitionDescription: "<i>\u200E</i>", sourceChanged: false, refreshSourceDigest: false }]).get("fr")).toEqual({ name: "invisible", description: "invisible" });
    expect(nameTranslationProblems([{ languageCode: "fr", formDefinitionName: `<${"n".repeat(200)}>`, formDefinitionDescription: "", sourceChanged: false, refreshSourceDigest: false }]).get("fr")).toEqual({ name: "tooLong" });
    expect(nameTranslationsRequest({ nameSourceLanguage: "en", revision: "3", entries: [{ languageCode: "fr", formDefinitionName: " Accueil ", formDefinitionDescription: "", sourceChanged: true, refreshSourceDigest: true }] })).toEqual({ nameSourceLanguage: "en", translations: [{ languageCode: "fr", formDefinitionName: "Accueil", formDefinitionDescription: null, refreshSourceDigest: true }] });
  });

  it("accepts angle brackets in title translations only (R-BF-10, preserve and escape)", () => {
    const rows = translationRows(draftLayout(), fields, "fr").map((row) => ({ ...row, value: "Accueil <a> & b" }));
    const problems = translationProblems(rows);
    expect(rows.filter((row) => row.text.kind === "title" || row.text.kind === "sectionTitle")).toHaveLength(2);
    for (const row of rows) {
      expect(problems.get(row.text.key), row.text.key).toBe(row.text.kind === "title" || row.text.kind === "sectionTitle" ? undefined : "markup");
    }
  });
});

describe("PG-036 page", () => {
  // The language pickers are the shared Radix Select: jsdom lacks the pointer-capture and scroll APIs it calls when it opens.
  beforeAll(() => {
    Element.prototype.hasPointerCapture ??= () => false;
    Element.prototype.releasePointerCapture ??= () => undefined;
    Element.prototype.scrollIntoView ??= () => undefined;
  });

  it("edits a translation in the target language (marked lang/dir) and saves it through the draft PUT with the draft revision", async () => {
    api.forms.saveDraft.mockImplementation((_id: string, request: { layoutJson: string }) => Promise.resolve({ result: { ...detail(parseLayout(request.layoutJson)).draft, draftRevision: 5, layoutJson: request.layoutJson } }));
    renderPage();
    const row = await screen.findByText("As on the document", { selector: "p[id$='-source']" });
    const item = row.closest("li")!;
    const input = within(item).getByRole("textbox");
    expect(input).toHaveAttribute("lang", "fr");
    expect(row).toHaveAttribute("lang", "en");
    fireEvent.change(input, { target: { value: "Comme sur le document" } });
    expect(screen.getByText("You have unsaved translations.")).toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: "Save translations" }));
    await waitFor(() => expect(api.forms.saveDraft).toHaveBeenCalledTimes(1));
    const [, request] = api.forms.saveDraft.mock.calls[0]! as [string, { expectedDraftRevision: number; layoutJson: string }];
    expect(request.expectedDraftRevision).toBe(4);
    const sent = parseLayout(request.layoutJson);
    expect(sent.layoutSchemaVersion).toBe(3);
    const name = sent.sections[0]!.elements[0] as FieldElement;
    expect(name.translations?.fr?.helpText).toEqual({ text: "Comme sur le document", sourceDigest: sourceDigest("As on the document") });
    expect(await screen.findByText(/Translations saved with draft revision 5/)).toBeInTheDocument();
  });

  it("shows a conflict with a reload action when the draft changed elsewhere (409)", async () => {
    api.forms.saveDraft.mockRejectedValue(new OperationError({ type: "failed", operationId: "op", status: 409, errorCode: "CONCURRENCY_CONFLICT", retryable: false }));
    renderPage();
    const input = within((await screen.findByText("As on the document", { selector: "p[id$='-source']" })).closest("li")!).getByRole("textbox");
    fireEvent.change(input, { target: { value: "Texte" } });
    fireEvent.click(screen.getByRole("button", { name: "Save translations" }));
    expect(await screen.findByText("The draft changed elsewhere")).toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: "Reload the draft" }));
    await waitFor(() => expect(api.forms.get).toHaveBeenCalledTimes(2));
  });

  it("refuses to save an invalid translation and marks the source-changed row with a review action", async () => {
    renderPage();
    const input = within((await screen.findByText("As on the document", { selector: "p[id$='-source']" })).closest("li")!).getByRole("textbox");
    fireEvent.change(input, { target: { value: "bad‮text" } });
    expect(screen.getByRole("button", { name: "Save translations" })).toBeDisabled();
    const problem = screen.getByText(/invisible formatting characters/);
    // The shared TextInput keeps the source text first in the description and adds the problem message after it.
    expect(input).toHaveAttribute("aria-invalid", "true");
    const describedBy = input.getAttribute("aria-describedby")!.split(" ");
    expect(describedBy[0]).toMatch(/-source$/);
    expect(describedBy).toContain(problem.id);
    const changed = screen.getByText("Given name", { selector: "p[id$='-source']" }).closest("li")!;
    expect(changed).toHaveAttribute("data-translation-state", "sourceChanged");
    fireEvent.click(within(changed).getByRole("button", { name: "Mark as reviewed" }));
    expect(screen.getByText("Given name", { selector: "p[id$='-source']" }).closest("li")).toHaveAttribute("data-translation-state", "current");
  });

  it("previews any of the ten languages, right-to-left for Arabic", async () => {
    const { container } = renderPage();
    await screen.findByText("As on the document", { selector: "p[id$='-source']" });
    const user = userEvent.setup();
    const picker = screen.getByRole("combobox", { name: "Preview language" });
    await user.click(picker);
    // Every language is offered by its native name, marked with its own language and direction.
    const arabic = await screen.findByRole("option", { name: "العربية" });
    expect(arabic).toHaveAttribute("lang", "ar");
    expect(arabic).toHaveAttribute("dir", "rtl");
    await user.click(arabic);
    expect(container.querySelector("[data-translation-preview] [data-form-language]")).toHaveAttribute("dir", "rtl");
    // The closed control shows the chosen native name in its own language and direction.
    expect(within(picker).getByText("العربية").closest("[lang]")).toHaveAttribute("lang", "ar");
    // Preview width is a named group of pressed-state buttons.
    const width = screen.getByRole("group", { name: "Preview width" });
    fireEvent.click(within(width).getByRole("button", { name: "Phone" }));
    expect(within(width).getByRole("button", { name: "Phone" })).toHaveAttribute("aria-pressed", "true");
  });

  it("is read-only without design authority", async () => {
    api.forms.get.mockResolvedValue({ result: detail(draftLayout(), false) });
    renderPage();
    await screen.findByText(/You can view the translations but not change them/);
    expect(screen.queryByRole("button", { name: "Save translations" })).toBeNull();
  });

  it("saves form-name translations with If-Match and asks to reload on 412", async () => {
    api.forms.replaceNameTranslations.mockRejectedValueOnce(new OperationError({ type: "failed", operationId: "op", status: 412, errorCode: "PRECONDITION_FAILED", retryable: false }));
    renderPage();
    const name = await screen.findByDisplayValue("Accueil");
    expect(name).toHaveAttribute("lang", "fr");
    const names = name.closest("[data-name-translations]") as HTMLElement;
    fireEvent.click(within(names).getByRole("button", { name: "Mark as reviewed" }));
    fireEvent.click(screen.getByRole("button", { name: "Save name translations" }));
    await waitFor(() => expect(api.forms.replaceNameTranslations).toHaveBeenCalledTimes(1));
    const [, request, revision] = api.forms.replaceNameTranslations.mock.calls[0]! as [string, { translations: Array<{ refreshSourceDigest: boolean }> }, string];
    expect(revision).toBe("3");
    expect(request.translations[0]!.refreshSourceDigest).toBe(true);
    expect(await screen.findByText("The name translations were changed elsewhere. Reload them before saving again.")).toBeInTheDocument();
  });
});

describe("D9-9a translation aspects", () => {
  const detailOf = (patch: Partial<LayoutChangeDetailResponse>) => ({ aspect: "LabelTranslation", significance: "Presentation", before: null, after: null, subject: null, tightened: false, languageCode: "ar", ...patch }) as LayoutChangeDetailResponse;

  it("words added, changed and removed translations with the text in its own language", () => {
    const { container, rerender } = render(<TranslationDetail detail={detailOf({ after: "الاسم" })} />);
    expect(container.textContent).toBe("Label translation added in العربية: الاسم");
    expect(container.querySelector("q")).toHaveAttribute("lang", "ar");
    expect(container.querySelector("q")).toHaveAttribute("dir", "rtl");
    rerender(<TranslationDetail detail={detailOf({ aspect: "OptionLabelTranslation", languageCode: "fr", before: "Ouvert", after: "Ouverte", subject: "Open" })} />);
    expect(container.textContent).toBe("Option label translation changed in Français: Ouvert → Ouverte for option Open");
    rerender(<TranslationDetail detail={detailOf({ aspect: "SourceLanguage", before: "en", after: "fr", languageCode: null })} />);
    expect(container.textContent).toBe("Source language: English → Français");
    rerender(<TranslationDetail detail={detailOf({ aspect: "Label", before: "a", after: "b" })} />);
    expect(container.textContent).toBe("");
  });

  it("summarizes per-language completeness in the publish review", () => {
    render(<TranslationCompletenessSummary impact={{ sourceLanguage: "en", translationCompleteness: [{ languageCode: "fr", translatedTextCount: 3, translatableTextCount: 5 }] }} />);
    expect(screen.getByText(/Source language/)).toHaveTextContent("Source language: English");
    expect(screen.getByRole("list", { name: "Translation completeness" })).toHaveTextContent("Français: 3 of 5 texts");
  });
});
