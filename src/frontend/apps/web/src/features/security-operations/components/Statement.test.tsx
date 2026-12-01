import { resetLanguageSource, setLanguageSource } from "@enterpriseforms/i18n";
import { render } from "@testing-library/react";
import { afterEach, describe, expect, it } from "vitest";
import { CommandsListStatement, Statement } from "./Statement";

afterEach(() => resetLanguageSource());

describe("Statement (server statements by code)", () => {
  it("renders a known code from the catalog in French and ignores the English text", () => {
    setLanguageSource({ getLanguage: () => "fr", subscribe: () => () => undefined });
    const { container } = render(<Statement code="SECURITY_INCIDENT_TECHNICAL_EVIDENCE_ONLY" fallback="English server sentence" />);
    expect(container).toHaveTextContent(/^Preuves techniques seulement/);
    expect(container.querySelector("[lang]")).toBeNull();
  });

  it("shows the server's English statement marked lang=en for a missing or unknown code", () => {
    setLanguageSource({ getLanguage: () => "fr", subscribe: () => () => undefined });
    const { container, rerender } = render(<Statement code={null} fallback="English server sentence" />);
    expect(container.querySelector('span[lang="en"]')).toHaveTextContent("English server sentence");
    rerender(<Statement code="SOME_FUTURE_CODE" fallback="Future sentence" />);
    expect(container.querySelector('span[lang="en"]')).toHaveTextContent("Future sentence");
    rerender(<Statement code="SOME_FUTURE_CODE" fallback={null} />);
    expect(container).toBeEmptyDOMElement();
  });

  it("inserts the list limit from the statement parameters, else from the response", () => {
    const { container, rerender } = render(<CommandsListStatement code="SECURITY_COMMANDS_UNRESOLVED_LIST" parameters={{ listLimit: 25 }} listLimit={50} fallback="x" />);
    expect(container).toHaveTextContent("at most 25");
    rerender(<CommandsListStatement code="SECURITY_COMMANDS_UNRESOLVED_LIST" parameters={null} listLimit={50} fallback="x" />);
    expect(container).toHaveTextContent("at most 50");
    rerender(<CommandsListStatement code={undefined} parameters={null} listLimit={50} fallback="Unresolved commands (server)" />);
    expect(container.querySelector('span[lang="en"]')).toHaveTextContent("Unresolved commands (server)");
  });
});
