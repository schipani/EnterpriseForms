import { resetLanguageSource } from "@enterpriseforms/i18n";
import { render, screen } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it } from "vitest";
import { bindConsoleLanguage, chooseConsoleLanguage, reloadConsoleLanguageChoice } from "../i18n/language";
import { LocalizedTextView } from "./ErrorText";
import { codedList } from "./format";
import { CodeLabel, RoleLabel, stateNode, Template } from "./labels";

beforeEach(() => {
  window.localStorage.clear();
  reloadConsoleLanguageChoice();
  bindConsoleLanguage();
});
afterEach(() => {
  window.localStorage.clear();
  reloadConsoleLanguageChoice();
  resetLanguageSource();
});

describe("CodeLabel (accessibility review m6)", () => {
  it("shows a known code as its catalog word", () => {
    render(<p data-testid="label">{stateNode("WaitingPeriod")}</p>);
    expect(screen.getByTestId("label")).toHaveTextContent(/^Waiting period$/);
    expect(screen.getByTestId("label").querySelector("code")).toBeNull();
  });

  it("frames an unknown code with a localized label and marks the code itself as an English technical identifier", () => {
    chooseConsoleLanguage("fr");
    render(
      <p data-testid="label">
        <CodeLabel area="state" code="Frozen" />
      </p>,
    );
    const label = screen.getByTestId("label");
    expect(label.textContent).toBe("Valeur non reconnue\u00a0: Frozen");
    const code = label.querySelector("code")!;
    expect(code.textContent).toBe("Frozen");
    expect(code.getAttribute("lang")).toBe("en");
  });

  it("renders roles and the no-role word", () => {
    chooseConsoleLanguage("fr");
    const { container } = render(
      <>
        <RoleLabel role="Designer" /> | <RoleLabel role={null} />
      </>,
    );
    expect(container.textContent).toBe("Concepteur | Aucun rôle");
  });

  it("fills a catalog sentence with nodes (a coded reason inside « Motif : … »)", () => {
    chooseConsoleLanguage("fr");
    const { container } = render(<Template messageKey="console.common.reason" values={{ reason: <CodeLabel area="closureReason" code="SomethingNew" /> }} />);
    expect(container.textContent).toBe("Motif\u00a0: Valeur non reconnue\u00a0: SomethingNew");
    expect(container.querySelector("code[lang=en]")?.textContent).toBe("SomethingNew");
  });
});

describe("Coded sentences isolate free-text values (accessibility review m5)", () => {
  it("wraps each free-text parameter in <bdi dir=auto> and keeps it as text", () => {
    chooseConsoleLanguage("fr");
    const [value] = codedList(
      "consequence",
      [{ code: "MEMBERSHIP_GRANTED", parameters: { subjectIdentifier: "شخص-1", issuerUri: "https://idp", organizationDisplayName: "<b>Acme</b> {Canada}", role: "Designer" } }],
      ["English"],
    );
    const { container } = render(
      <p>
        <LocalizedTextView value={value!} />
      </p>,
    );
    const isolated = [...container.querySelectorAll("bdi")];
    expect(isolated.map((element) => element.textContent)).toEqual(["شخص-1", "https://idp", "<b>Acme</b> {Canada}"]);
    expect(isolated.every((element) => element.getAttribute("dir") === "auto")).toBe(true);
    expect(container.querySelector("b")).toBeNull();
    expect(container.textContent).toContain("avec le rôle de concepteur.");
  });
});

describe("Free-text coded parameters are verbatim plain text (BE-TEXT request 23)", () => {
  const VALUE = "<b>x</b>{count}";
  const cases = [
    { code: "MEMBERSHIP_GRANTED", parameters: { subjectIdentifier: VALUE, issuerUri: VALUE, organizationDisplayName: VALUE, role: "None" }, area: "consequence" as const, expected: 3 },
    { code: "SECURITY_ADMINISTRATOR_GRANTED", parameters: { subjectIdentifier: VALUE, issuerUri: VALUE, organizationDisplayName: VALUE }, area: "consequence" as const, expected: 3 },
    { code: "RECOVERY_REMOVES_ADMINISTRATORS", parameters: { incidentReference: VALUE, removedCount: 2 }, area: "consequence" as const, expected: 1 },
    { code: "OWNER_MEMBER_ELSEWHERE", parameters: { subjectIdentifier: VALUE, organizationCount: 4 }, area: "warning" as const, expected: 1 },
  ];
  for (const language of ["en", "fr"] as const) {
    for (const item of cases) {
      it(`${item.code} (${language})`, () => {
        chooseConsoleLanguage(language);
        const [value] = codedList(item.area, [{ code: item.code, parameters: item.parameters }], ["English"]);
        expect(value!.english).toBe(false);
        const { container } = render(
          <p>
            <LocalizedTextView value={value!} />
          </p>,
        );
        // Appears verbatim: not interpreted as markup, and `{count}` inside a value is never filled or formatted.
        expect(container.textContent!.split(VALUE).length - 1).toBe(item.expected);
        expect(container.querySelector("b")).toBeNull();
        expect([...container.querySelectorAll("bdi")].every((element) => element.textContent === VALUE)).toBe(true);
      });
    }
  }
});
