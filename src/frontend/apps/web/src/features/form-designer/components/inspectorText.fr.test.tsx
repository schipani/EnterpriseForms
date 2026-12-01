import type { FieldDefinitionResponse, LayoutComparisonResponse, PublishImpactResponse } from "@enterpriseforms/api-client";
import { placeAtCell } from "@enterpriseforms/form-designer";
import { emptyLayout, type FieldElement, type FormLayout, type LayoutElement } from "@enterpriseforms/form-renderer";
import { resetLanguageSource, setLanguageSource } from "@enterpriseforms/i18n";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render, screen, within } from "@testing-library/react";
import type { ReactNode } from "react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

/**
 * Phase C14 (L-WEB-1): the designer inspector's areas render their interface text in Canadian French when the interface
 * language is French — the dropdown options editor, the field security section, the conditional rules tab, the layout
 * comparison and the publish review. Designer content (field labels, option labels, section titles, changed values) is shown
 * unchanged, and the server's code-less English statements are marked `lang="en"`.
 */

const api = { forms: { updateOptions: vi.fn(), syncOptions: vi.fn() } };

vi.mock("@enterpriseforms/app-runtime", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@enterpriseforms/app-runtime")>()),
  useApi: () => api,
}));

vi.mock("@tanstack/react-router", () => ({
  Link: ({ children, to }: { children: ReactNode; to: string }) => <a href={to}>{children}</a>,
}));

const { OptionsEditor } = await import("./OptionsEditor");
const { FieldSecuritySection } = await import("./FieldSecuritySection");
const { RulesTab } = await import("./RulesTab");
const { LayoutComparisonView } = await import("./LayoutComparisonView");
const { PublishReview, publishGate } = await import("./PublishReview");
const { comparisonSummary, describeDetail } = await import("./comparisonText");

const NBSP = "\u00A0";
const id = (n: number) => `0199a2b3-c4d5-7e6f-8123-${n.toString().padStart(12, "0")}`;

function fieldResponse(n: number, name: string, dataType: string, options: Array<{ key: string; label: string }> = []): FieldDefinitionResponse {
  return {
    fieldDefinitionId: id(n),
    fieldKey: name.toLowerCase().replace(/\W+/g, "_"),
    fieldDisplayName: name,
    fieldDataType: dataType,
    optionSelectionMode: dataType === "Option" ? "Single" : null,
    optionListId: null,
    fieldClassification: "Internal",
    fieldProtectionMode: "Standard",
    options: options.map((option, index) => ({ fieldOptionId: id(100 + index), optionKey: option.key, optionDisplayText: option.label, optionSortOrder: index, isActive: true, optionListItemId: null })),
  } as unknown as FieldDefinitionResponse;
}

function withQueryClient(children: ReactNode) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } });
  return render(<QueryClientProvider client={client}>{children}</QueryClientProvider>);
}

beforeEach(() => {
  vi.clearAllMocks();
  setLanguageSource({ getLanguage: () => "fr", subscribe: () => () => undefined });
});

afterEach(() => {
  resetLanguageSource();
});

describe("form designer inspector in French", () => {
  it("options editor: headings, actions and labels in French; option labels unchanged", () => {
    const field = fieldResponse(1, "Statut", "Option", [
      { key: "open", label: "Open" },
      { key: "closed", label: "Closed" },
    ]);
    const element = { kind: "field", fieldDefinitionId: field.fieldDefinitionId, control: "select", label: "Statut", required: false, layout: { columnSpan: 2, startOnNewRow: false } } as FieldElement;
    withQueryClient(<OptionsEditor formDefinitionId="form" field={field} element={element} canDesign onElementChange={() => undefined} />);
    expect(screen.getByRole("region", { name: "Options de Statut" })).toBeInTheDocument();
    expect(screen.getByText("Choix unique")).toBeInTheDocument();
    expect(screen.getByRole("textbox", { name: "Libellé de l'option 1" })).toHaveValue("Open");
    expect(screen.getByRole("button", { name: "Enregistrer les options" })).toBeInTheDocument();
    expect(screen.queryByText("Save options")).not.toBeInTheDocument();
  });

  it("field security section: legend, classification label and the encryption explanation", () => {
    render(<FieldSecuritySection dataType="String" classification="Confidential" encryptChoice policy={undefined} policyPending={false} onClassificationChange={() => undefined} onEncryptChoiceChange={() => undefined} />);
    expect(screen.getByText("Sécurité et chiffrement")).toBeInTheDocument();
    expect(screen.getByText("Activé (obligatoire)")).toBeInTheDocument();
    expect(screen.getByText(/^Chiffré pour la confidentialité/)).toBeInTheDocument();
  });

  it("rules tab: behaviour, visibility rule, operator labels and the preview in French; field names unchanged", () => {
    const fields = [fieldResponse(1, "Nom de famille", "String"), fieldResponse(2, "Remarque", "String")];
    const target: LayoutElement = { kind: "field", fieldDefinitionId: id(2), control: "text", label: "Remarque", required: false, layout: { columnSpan: 1, startOnNewRow: false }, visibleWhen: { op: "and", conditions: [{ op: "equals", fieldDefinitionId: id(1), value: "Tremblay" }] } } as LayoutElement;
    const source: LayoutElement = { kind: "field", fieldDefinitionId: id(1), control: "text", label: "Nom de famille", required: false, layout: { columnSpan: 1, startOnNewRow: false } } as LayoutElement;
    const layout: FormLayout = [source, target].reduce((current, element, index) => placeAtCell(current, 0, element, 1, index * 2 + 1).layout, emptyLayout("Intake"));
    render(<RulesTab layout={layout} element={target as FieldElement} field={fields[1]!} fields={fields} canDesign onElementChange={() => undefined} />);
    expect(screen.getByRole("heading", { name: "Comportement" })).toBeInTheDocument();
    expect(screen.getByRole("checkbox", { name: "Afficher dans le formulaire" })).toBeInTheDocument();
    expect(screen.getByRole("heading", { name: "Visibilité" })).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Retirer la condition 1.1" })).toBeInTheDocument();
    expect(screen.getByRole("heading", { name: "Essayez avec des valeurs d'exemple" })).toBeInTheDocument();
    expect(screen.getByTestId("rule-preview-result")).toHaveTextContent("Avec ces valeurs, ce champ est masqué et facultatif.");
    // The stable data attributes never derive from the translated label.
    expect(document.querySelector("[data-rule-editor='visibility']")).not.toBeNull();
    // R-PG036-7: the rule summary is worded in the interface language (field names carry the source language).
    expect(screen.getByTestId("visibility-summary")).toHaveAttribute("lang", "fr");
  });

  it("comparison wording uses French text, guillemets and plurals; designer values are unchanged", () => {
    const detail = { aspect: "MaxLength", significance: "Behaviour", before: "100", after: "50", subject: null, tightened: true };
    expect(describeDetail(detail)).toBe(`Longueur maximale${NBSP}: «${NBSP}100${NBSP}» → «${NBSP}50${NBSP}» (plus strict)`);
    expect(comparisonSummary({ addedCount: 2, removedCount: 1, behaviourChangeCount: 0, presentationChangeCount: 0, hasChanges: true })).toBe("2 ajouts, 1 retrait de la disposition.");
  });

  const comparison: LayoutComparisonResponse = {
    addedCount: 1,
    removedCount: 1,
    behaviourChangeCount: 0,
    presentationChangeCount: 0,
    hasChanges: true,
    changes: [
      { target: "Field", elementId: "f-alias", changeType: "Added", significance: "Structure", label: "Alias", sectionTitle: "Principal", details: [], labelMissing: false },
      { target: "Field", elementId: "f-phone", changeType: "Removed", significance: "Structure", label: "Téléphone", sectionTitle: "Principal", details: [], labelMissing: false },
    ],
  };

  it("layout comparison: group headings and summary in French", () => {
    render(<LayoutComparisonView comparison={comparison} fromLabel="v1" toLabel="v2" />);
    expect(screen.getAllByRole("heading").map((heading) => heading.textContent)).toEqual(["Ajouts (1)", "Retraits de la disposition (1)"]);
    expect(within(screen.getByRole("list", { name: "Ajouts" })).getByText("Alias")).toBeInTheDocument();
    expect(screen.getByText("v1 → v2 :")).toBeInTheDocument();
  });

  it("publish review: French titles and counts; the server's code-less statements are marked as English", () => {
    const impact: PublishImpactResponse = {
      formDefinitionId: "form",
      sourceLanguage: "en",
      draftRevision: 7,
      currentVersionNumber: 1,
      nextVersionNumber: 2,
      versionBehavior: "Latest",
      canPublish: true,
      blockedReasonCode: null,
      blockedReason: null,
      comparison,
      notices: [{ code: "NEW_REQUIRED_FIELDS", severity: "Attention", elementLabels: ["Alias"] }],
      records: { visibleRecordCount: 3, shownWithNewVersionCount: 3, editedWithNewVersionCount: 3, unavailableRecordCount: 0, authorizationRevision: 9, countsAreApproximate: true, scopeStatement: "Counts cover only records you can discover." },
      dataStatement: "Publishing creates a new immutable version. It never deletes or changes stored values.",
    } as unknown as PublishImpactResponse;
    const query = { data: impact, isError: false, error: null } as unknown as Parameters<typeof PublishReview>[0]["impact"];
    render(<PublishReview impact={query} onRetry={() => undefined} />);
    expect(screen.getByText("La publication ne modifie jamais les valeurs enregistrées")).toBeInTheDocument();
    expect(within(screen.getByRole("list", { name: "Incidence possible" })).getByText(/Champs nouvellement obligatoires :/)).toBeInTheDocument();
    expect(within(screen.getByRole("list", { name: "Incidence approximative sur les fiches" })).getByText("3 fiches de ce formulaire que vous pouvez voir.")).toBeInTheDocument();
    expect(screen.getByText("Modifications de la v1 à la v2")).toBeInTheDocument();
    expect(screen.getByText("Counts cover only records you can discover.")).toHaveAttribute("lang", "en");
    expect(screen.getByText(/It never deletes or changes stored values/)).toHaveAttribute("lang", "en");
  });

  it("publish gate messages are French", () => {
    expect(publishGate({ data: undefined, isError: false, isFetching: true }, 7).message).toMatch(/^La publication|^Publier/);
  });
});
