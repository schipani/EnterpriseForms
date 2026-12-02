import { resetLanguageSource, setLanguageSource } from "@enterpriseforms/i18n";
import { render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it } from "vitest";
import { FieldSearchScopeStatement } from "./FieldSearchScopeStatement";

/** C14 §3.3: the Advanced Search scope statement is rendered from its code and typed parameters, never from the English sentence. */

const language = (code: string) => setLanguageSource({ getLanguage: () => code, subscribe: () => () => undefined });
const SERVER = "Complete: all 12 records of this form (server sentence).";

afterEach(() => resetLanguageSource());

describe("FieldSearchScopeStatement", () => {
  it("renders each scope code in French with its counts", () => {
    language("fr-CA");
    const parameters = { scopeRecordCount: 12, pendingCreationCount: 1 } as never;
    const { container, rerender } = render(<FieldSearchScopeStatement result={{ scopeStatement: SERVER, scopeStatementCode: "FIELD_SEARCH_SCOPE_VERIFIED", scopeStatementParameters: parameters }} />);
    expect(container.textContent).toMatch(/^Recherche complète\u00a0: les 12 fiches de ce formulaire .* ont été vérifiées/);
    expect(container.textContent).toContain("ne peuvent pas correspondre\u00a0: 1.");
    expect(container.textContent).not.toContain(SERVER);
    rerender(<FieldSearchScopeStatement result={{ scopeStatement: SERVER, scopeStatementCode: "FIELD_SEARCH_SCOPE_VERIFIED_INDEX_FALLBACK", scopeStatementParameters: parameters }} />);
    expect(container.textContent).toContain("L'index de recherche n'a pas pu répondre");
    rerender(<FieldSearchScopeStatement result={{ scopeStatement: SERVER, scopeStatementCode: "FIELD_SEARCH_SCOPE_INDEXED", scopeStatementParameters: { scopeRecordCount: 1, pendingCreationCount: 0 } as never }} />);
    expect(container.textContent).toMatch(/^Recherche complète\u00a0: 1 fiche de ce formulaire .* a été parcourue/);
  });

  it("uses English plural forms", () => {
    language("en");
    render(<FieldSearchScopeStatement result={{ scopeStatement: SERVER, scopeStatementCode: "FIELD_SEARCH_SCOPE_INDEXED", scopeStatementParameters: { scopeRecordCount: 1, pendingCreationCount: 0 } as never }} />);
    expect(screen.getByText(/^Complete: the 1 record of this form that you can find was searched/)).toBeInTheDocument();
  });

  it("keeps the server sentence, marked English, for an unknown code or missing parameters", () => {
    language("fr");
    const { rerender } = render(<FieldSearchScopeStatement result={{ scopeStatement: SERVER, scopeStatementCode: "FUTURE_SCOPE", scopeStatementParameters: { scopeRecordCount: 1, pendingCreationCount: 0 } as never }} />);
    expect(screen.getByText(SERVER).getAttribute("lang")).toBe("en");
    rerender(<FieldSearchScopeStatement result={{ scopeStatement: SERVER, scopeStatementCode: "FIELD_SEARCH_SCOPE_VERIFIED", scopeStatementParameters: null }} />);
    expect(screen.getByText(SERVER).getAttribute("lang")).toBe("en");
  });
});
