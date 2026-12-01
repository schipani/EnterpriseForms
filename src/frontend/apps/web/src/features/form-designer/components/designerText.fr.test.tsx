import { placeAtCell, planGridOperation } from "@enterpriseforms/form-designer";
import { emptyLayout, type FormLayout, type LayoutElement } from "@enterpriseforms/form-renderer";
import { resetLanguageSource, setLanguageSource } from "@enterpriseforms/i18n";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { fireEvent, render, screen } from "@testing-library/react";
import type { ReactNode } from "react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

/**
 * Phase C14 (L-WEB-1): the designer's dialogs and notices render their interface text in Canadian French when the interface
 * language is French — the record-layout dialog with its impact summary and reason check, the Clear/Delete row confirmation,
 * the Remove section dialog and the Authority registration notice. User-authored text (section titles, field labels) and the
 * server's code-less English scope statement are shown unchanged; the latter is marked `lang="en"`.
 */

const api = { forms: { changeVersionBehavior: vi.fn(), versionBehaviorImpact: vi.fn(), authorityRegistration: vi.fn(), recoverAuthorityRegistration: vi.fn() } };

vi.mock("@enterpriseforms/app-runtime", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@enterpriseforms/app-runtime")>()),
  useApi: () => api,
}));

vi.mock("@tanstack/react-router", () => ({
  Link: ({ children, to }: { children: ReactNode; to: string }) => <a href={to}>{children}</a>,
}));

const { VersionBehaviorDialog, versionBehaviorReasonProblem } = await import("./VersionBehaviorDialog");
const { GridOperationDialog } = await import("./GridOperationDialog");
const { RemoveSectionDialog } = await import("./RemoveSectionDialog");
const { AuthorityRegistrationNotice } = await import("./AuthorityRegistrationNotice");

const NBSP = " ";
const id = (n: number) => `0199a2b3-c4d5-7e6f-8123-${n.toString().padStart(12, "0")}`;
const field = (n: number, label: string): LayoutElement => ({ kind: "field", fieldDefinitionId: id(n), control: "text", label, required: false, layout: { columnSpan: 1, startOnNewRow: false } }) as LayoutElement;

function intakeLayout(): FormLayout {
  return [field(1, "Nom de famille"), field(2, "Note")].reduce((layout, element, index) => placeAtCell(layout, 0, element, 1, index * 2 + 1).layout, emptyLayout("Intake"));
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

describe("form designer dialogs in French", () => {
  it("record layout dialog: choices, impact summary and reason check", async () => {
    api.forms.versionBehaviorImpact.mockResolvedValue({
      result: {
        visibleRecordCount: 5,
        viewLayoutChangeCount: 1,
        editLayoutChangeCount: 0,
        unavailableRecordCount: 0,
        recordsByCreatedVersion: [{ versionNumber: 1, recordCount: 4 }],
        scopeStatement: "Counts cover only records you can discover.",
      },
    });
    withQueryClient(<VersionBehaviorDialog target={{ formDefinitionId: "f1", formDefinitionName: "Accueil", formDefinitionRevision: 4, versionBehavior: "Latest" }} onClose={vi.fn()} onChanged={vi.fn()} />);
    expect(screen.getByRole("dialog", { name: "Disposition des fiches" })).toBeInTheDocument();
    expect(screen.getByRole("radio", { name: /Version publiée actuelle \(réglage actuel\)/ })).toBeChecked();
    expect(screen.getByRole("button", { name: "Changer la disposition des fiches" })).toBeDisabled();
    fireEvent.click(screen.getByRole("radio", { name: /Version de création de la fiche/ }));
    expect(await screen.findByText("5 fiches de ce formulaire que vous pouvez voir.")).toBeInTheDocument();
    expect(screen.getByText("1 fiche serait affichée avec une disposition différente.")).toBeInTheDocument();
    expect(screen.getByText("Aucune ne serait modifiée avec une disposition différente.")).toBeInTheDocument();
    expect(screen.getByText("Créées avec la v1 : 4 fiches")).toBeInTheDocument();
    expect(screen.getByText("Counts cover only records you can discover.")).toHaveAttribute("lang", "en");
    expect(screen.queryByText("Record layout")).not.toBeInTheDocument();
    expect(screen.queryByText(/records of this form/)).not.toBeInTheDocument();
    expect(versionBehaviorReasonProblem("ab")).toBe("Entrez une raison d'au moins 3 caractères.");
  });

  it("Clear row confirmation names the row and counts the fields in French", () => {
    const plan = planGridOperation(intakeLayout(), { sectionKey: "main", kind: "clearRow", row: 1 });
    if (!plan.ok) {
      throw new Error(plan.message);
    }
    render(<GridOperationDialog plan={plan} sectionTitle="Intake" fieldName={() => "?"} onConfirm={vi.fn()} onClose={vi.fn()} />);
    const dialog = screen.getByRole("dialog", { name: `Vider la rangée — Rangée 1 de «${NBSP}Intake${NBSP}» ?` });
    expect(dialog).toHaveTextContent("2 champs seront retirés de la disposition :");
    expect(dialog).toHaveTextContent("Nom de famille");
    expect(dialog).toHaveTextContent(/conserve la rangée sous forme de quatre cellules vides/);
    expect(screen.getByRole("button", { name: "Annuler" })).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Vider la rangée" })).toBeEnabled();
    expect(dialog).not.toHaveTextContent(/will be removed/);
  });

  it("Remove section dialog asks what happens to the items, in French", () => {
    const onConfirm = vi.fn();
    render(<RemoveSectionDialog layout={intakeLayout()} sectionIndex={0} onConfirm={onConfirm} onClose={vi.fn()} />);
    expect(screen.getByRole("dialog", { name: `Retirer la section «${NBSP}Intake${NBSP}» ?` })).toBeInTheDocument();
    expect(screen.getByText("Que faire de ces 2 éléments ?")).toBeInTheDocument();
    fireEvent.click(screen.getByRole("radio", { name: /Retirer les 2 éléments de la disposition seulement/ }));
    fireEvent.click(screen.getByRole("button", { name: "Retirer la section" }));
    expect(onConfirm).toHaveBeenCalledWith(expect.anything(), "Section Intake retirée ; 2 éléments retirés de la disposition et conservés dans le catalogue des champs");
    expect(screen.queryByText(/Remove section/)).not.toBeInTheDocument();
  });

  it("Authority registration notice offers the retry in French", async () => {
    api.forms.authorityRegistration.mockResolvedValueOnce({ result: { formDefinitionId: "f1", currentVersionNumber: 2, registeredVersionNumber: 1, pendingVersionNumber: 2, registrationState: "Pending", outcome: null, failureReason: null } });
    withQueryClient(<AuthorityRegistrationNotice formDefinitionId="f1" />);
    expect(await screen.findByText("Cette version n'est pas encore inscrite auprès de l'Autorité")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Réessayer l'inscription" })).toBeInTheDocument();
    expect(screen.queryByText(/not yet registered/)).not.toBeInTheDocument();
  });
});
