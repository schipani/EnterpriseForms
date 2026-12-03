import "@testing-library/jest-dom/vitest";
import { resetLanguageSource, setLanguageSource } from "@enterpriseforms/i18n";
import { FALLBACK_SETTINGS, setActiveFormatting } from "@enterpriseforms/ui";
import { act, fireEvent, render, renderHook, screen, within } from "@testing-library/react";
import axe from "axe-core";
import { useState } from "react";
import { afterEach, beforeAll, describe, expect, it } from "vitest";
import { applyCatalog, catalogInitialValues, dependencyRequests, unavailableOptionErrors, valueStatusKey, valueStatusesOf, type RendererCatalog } from "./catalog";
import { enabledFormLanguages, useFormDisplayLanguage } from "./FormLanguageSelector";
import { FormRenderer } from "./FormRenderer";
import type { GroupValueMap } from "./groups";
import { newOccurrence } from "./groups";
import type { FormLayout } from "./layout";
import { readUnparsedNumber, unparsedNumberValue, validateValues, type RendererField } from "./validation";

/**
 * Phase C14b in the renderer (WP-0 §3.4, §3.6, §3.10; AC-C14b-05, 08, 13, 17, 24, 26): organization availability of options,
 * catalogue-dependent dropdowns (layout v3 optionDependency), list defaults, stored-value statuses, refusal mapping, strict
 * locale-aware numbers and disabled form languages. Everything here is presentation; the server enforces each rule.
 */

beforeAll(() => {
  Element.prototype.hasPointerCapture ??= () => false;
  Element.prototype.releasePointerCapture ??= () => undefined;
  Element.prototype.scrollIntoView ??= () => undefined;
});
afterEach(() => {
  resetLanguageSource();
  setActiveFormatting(FALLBACK_SETTINGS);
});

const COUNTRY = "0199a2b3-c4d5-7e6f-8123-000000000001";
const PROVINCE = "0199a2b3-c4d5-7e6f-8123-000000000002";
const COUNT = "0199a2b3-c4d5-7e6f-8123-000000000003";
const PROVINCE_LIST = "0199a2b3-c4d5-7e6f-8123-0000000000a2";
const item = (n: number) => `0199a2b3-c4d5-7e6f-8123-1000000000${String(n).padStart(2, "0")}`;
const id = (n: number) => `0199a2b3-c4d5-7e6f-8123-2000000000${String(n).padStart(2, "0")}`;

const fields: RendererField[] = [
  {
    fieldDefinitionId: COUNTRY,
    fieldKey: "country",
    fieldDisplayName: "Country",
    fieldDataType: "Option",
    optionListId: "0199a2b3-c4d5-7e6f-8123-0000000000a1",
    options: [
      { fieldOptionId: id(1), optionKey: "ca", optionDisplayText: "Canada", optionSortOrder: 1, isActive: true, optionListItemId: item(1) },
      { fieldOptionId: id(2), optionKey: "us", optionDisplayText: "United States", optionSortOrder: 2, isActive: true, optionListItemId: item(2) },
      { fieldOptionId: id(3), optionKey: "mx", optionDisplayText: "Mexico", optionSortOrder: 3, isActive: true, optionListItemId: item(3) },
    ],
  },
  {
    fieldDefinitionId: PROVINCE,
    fieldKey: "province",
    fieldDisplayName: "Province or state",
    fieldDataType: "Option",
    optionListId: PROVINCE_LIST,
    options: [
      { fieldOptionId: id(11), optionKey: "on", optionDisplayText: "Ontario", optionSortOrder: 1, isActive: true, optionListItemId: item(11) },
      { fieldOptionId: id(12), optionKey: "qc", optionDisplayText: "Quebec", optionSortOrder: 2, isActive: true, optionListItemId: item(12) },
      { fieldOptionId: id(13), optionKey: "ny", optionDisplayText: "New York", optionSortOrder: 3, isActive: true, optionListItemId: item(13) },
      { fieldOptionId: id(14), optionKey: "jal", optionDisplayText: "Jalisco", optionSortOrder: 4, isActive: true, optionListItemId: item(14) },
    ],
  },
  { fieldDefinitionId: COUNT, fieldKey: "count", fieldDisplayName: "Count", fieldDataType: "Decimal", options: [] },
];

const layout: FormLayout = {
  layoutSchemaVersion: 3,
  sourceLanguage: "en",
  title: "Address",
  sections: [
    {
      sectionKey: "main",
      gridColumns: 4,
      elements: [
        { kind: "field", fieldDefinitionId: COUNTRY, control: "select", label: "Country", required: false, layout: { columnSpan: 2, startOnNewRow: false }, defaultOptionKeys: ["us"] },
        { kind: "field", fieldDefinitionId: PROVINCE, control: "select", label: "Province or state", required: false, layout: { columnSpan: 2, startOnNewRow: false }, optionDependency: { parentFieldDefinitionId: COUNTRY } },
        { kind: "field", fieldDefinitionId: COUNT, control: "text", label: "Count", required: false, layout: { columnSpan: 4, startOnNewRow: true } },
      ],
    },
  ],
};

const loaded: RendererCatalog = { dependentChoices: { [PROVINCE]: { ca: ["on", "qc"], us: ["ny"], mx: ["jal"] } } };

async function axeViolations(container: HTMLElement): Promise<string[]> {
  const result = await axe.run(container, { rules: { "color-contrast": { enabled: false } } });
  return result.violations.map((violation) => violation.id);
}

function Harness({ initial, catalog }: { initial: Record<string, string>; catalog: RendererCatalog }) {
  const [values, setValues] = useState(initial);
  return (
    <>
      <FormRenderer layout={layout} fields={fields} values={values} catalog={catalog} breakpoint="desktop" onChange={(key, value) => setValues((current) => ({ ...current, [key]: value }))} />
      <output data-testid="values">{JSON.stringify(values)}</output>
    </>
  );
}

const valuesOf = () => JSON.parse(screen.getByTestId("values").textContent ?? "{}") as Record<string, string>;
const comboboxes = () => screen.getAllByRole("combobox");

describe("organization availability of options (§4G)", () => {
  it("an organization-disabled option is not offered anew; a stored one stays visible, labelled and not selectable", () => {
    const catalog: RendererCatalog = { ...loaded, disabledOptionKeys: { [COUNTRY]: ["mx"] } };
    render(<FormRenderer layout={layout} fields={fields} values={{ country: "mx", province: "jal" }} catalog={catalog} breakpoint="desktop" onChange={() => undefined} />);
    expect(comboboxes()[0]).toHaveTextContent("Mexico (disabled by organization)");
    fireEvent.keyDown(comboboxes()[0]!, { key: "ArrowDown" });
    const options = screen.getAllByRole("option");
    expect(options.map((option) => option.textContent)).toEqual(["Canada", "United States", "Mexico (disabled by organization)"]);
    expect(options[2]).toHaveAttribute("aria-disabled", "true");
    expect(screen.getByText(/The saved choice is kept but cannot be chosen again/)).toBeInTheDocument();
    // Client validation mirrors the server's refusal (the server refuses with ORGANIZATION_OPTION_DISABLED).
    const applied = applyCatalog(layout, fields, catalog);
    expect(validateValues(applied.layout, applied.fields, { country: "mx" }, "edit")).toEqual({ country: "Country: the selected option has been disabled by your organization; choose another" });
  });

  it("read-only views show the server status of stored values, in French too (« Désactivée par l'organisation »)", () => {
    const statuses = valueStatusesOf([
      { fieldKey: "country", stringValue: "mx", availabilityStatus: "DisabledByOrganization" },
      { fieldKey: "province", stringValue: "ny", availabilityStatus: "IncompatibleWithParent" },
    ]);
    expect(statuses).toEqual({ [valueStatusKey(null, "country", "mx")]: "DisabledByOrganization", [valueStatusKey(null, "province", "ny")]: "IncompatibleWithParent" });
    const { unmount } = render(<FormRenderer layout={layout} fields={fields} values={{ country: "mx", province: "ny" }} catalog={{ valueStatuses: statuses }} readOnly breakpoint="desktop" />);
    expect(screen.getByText("(disabled by organization)")).toBeInTheDocument();
    expect(screen.getByText("(does not fit the selected parent value)")).toBeInTheDocument();
    unmount();
    setLanguageSource({ getLanguage: () => "fr", subscribe: () => () => undefined });
    render(<FormRenderer layout={layout} fields={fields} values={{ country: "mx" }} catalog={{ valueStatuses: statuses }} readOnly breakpoint="desktop" />);
    expect(screen.getByText("(désactivée par l'organisation)")).toBeInTheDocument();
  });

  it("a designer-deactivated stored value keeps « no longer available »", () => {
    render(<FormRenderer layout={layout} fields={fields} values={{ country: "us" }} catalog={{ valueStatuses: { [valueStatusKey(null, "country", "us")]: "DeactivatedByDesigner" } }} readOnly breakpoint="desktop" />);
    expect(screen.getByText("(no longer available)")).toBeInTheDocument();
  });

  it("an unverified catalogue shows a nonsensitive notice and still shows the stored values unchanged (m3)", () => {
    render(<FormRenderer layout={layout} fields={fields} values={{ country: "ca" }} catalog={{ integrityUnverifiedTypes: ["LIST_OPTION"] }} readOnly breakpoint="desktop" />);
    expect(screen.getByText(/could not be verified/)).toBeInTheDocument();
    expect(screen.getByText("Canada")).toBeInTheDocument();
  });
});

describe("catalogue-dependent dropdowns (layout v3 optionDependency, AC-C14b-13)", () => {
  it("offers only the children of the parent's selection, in the field's order", () => {
    render(<Harness initial={{ country: "ca", province: "" }} catalog={loaded} />);
    fireEvent.keyDown(comboboxes()[1]!, { key: "ArrowDown" });
    expect(screen.getAllByRole("option").map((option) => option.textContent)).toEqual(["Ontario", "Quebec"]);
  });

  it("the client clears an incompatible child after a parent change and keeps a compatible one", () => {
    render(<Harness initial={{ country: "ca", province: "on" }} catalog={loaded} />);
    fireEvent.keyDown(comboboxes()[0]!, { key: "ArrowDown" });
    fireEvent.click(screen.getByRole("option", { name: "United States" }));
    expect(valuesOf()).toEqual({ country: "us", province: "" });
    expect(screen.getByText(/cleared: the choice is not available/)).toBeInTheDocument();
  });

  it("while the new parent's children are being fetched nothing is cleared; once they arrive an incompatible child is cleared", () => {
    const pending: RendererCatalog = { dependentChoices: { [PROVINCE]: { ca: ["on", "qc"] } }, pendingParentKeys: { [PROVINCE]: [] } };
    function Live() {
      const [values, setValues] = useState<Record<string, string>>({ country: "ca", province: "on" });
      const country = values.country ?? "";
      const catalog: RendererCatalog = country === "us" && !ready ? { ...pending, pendingParentKeys: { [PROVINCE]: ["us"] } } : ready ? loaded : pending;
      return (
        <>
          <FormRenderer layout={layout} fields={fields} values={values} catalog={catalog} breakpoint="desktop" onChange={(key, value) => setValues((current) => ({ ...current, [key]: value }))} />
          <output data-testid="values">{JSON.stringify(values)}</output>
        </>
      );
    }
    let ready = false;
    const view = render(<Live />);
    fireEvent.keyDown(comboboxes()[0]!, { key: "ArrowDown" });
    fireEvent.click(screen.getByRole("option", { name: "United States" }));
    expect(valuesOf()).toEqual({ country: "us", province: "on" });
    expect(comboboxes()[1]).toBeDisabled();
    expect(screen.getByText("Loading the choices for this selection.")).toBeInTheDocument();
    ready = true;
    view.rerender(<Live />);
    expect(valuesOf()).toEqual({ country: "us", province: "" });
  });

  it("a stored historical incompatible pair is preserved, labelled and never cleared by rendering", () => {
    const catalog: RendererCatalog = { ...loaded, valueStatuses: { [valueStatusKey(null, "province", "on")]: "IncompatibleWithParent" } };
    render(<Harness initial={{ country: "us", province: "on" }} catalog={catalog} />);
    expect(valuesOf()).toEqual({ country: "us", province: "on" });
    expect(comboboxes()[1]).toHaveTextContent("Ontario");
    expect(screen.getByText(/The saved choice is kept but cannot be chosen again/)).toBeInTheDocument();
  });

  it("requests one list lookup per child and distinct parent selection, in the record and in every entry", () => {
    const groups: GroupValueMap = { addresses: [{ formRecordGroupId: null, clientKey: "a", values: { country: "us" } }, { formRecordGroupId: null, clientKey: "b", values: { country: "ca" } }] };
    const requests = dependencyRequests(layout, fields, { country: "ca" }, groups);
    expect(requests.map((request) => `${request.parentOptionKey}:${request.parentOptionListItemId}:${request.childOptionListId}`)).toEqual([`ca:${item(1)}:${PROVINCE_LIST}`, `us:${item(2)}:${PROVINCE_LIST}`]);
  });
});

describe("new-record default preselection (§4F precedence, AC-C14b-26)", () => {
  const starting = { country: "us" }; // the form's default
  it("the organization list default wins over the form default when it is available", () => {
    expect(catalogInitialValues(layout, fields, { organizationDefaults: { [COUNTRY]: "ca" } }, starting)).toEqual({ country: "ca" });
  });
  it("a disabled organization default falls back to the form default", () => {
    expect(catalogInitialValues(layout, fields, { organizationDefaults: { [COUNTRY]: "ca" }, disabledOptionKeys: { [COUNTRY]: ["ca"] } }, starting)).toEqual({ country: "us" });
  });
  it("a dependent dropdown's default must fit its parent's starting selection", () => {
    expect(catalogInitialValues(layout, fields, { ...loaded, organizationDefaults: { [COUNTRY]: "ca", [PROVINCE]: "on" } }, starting)).toEqual({ country: "ca", province: "on" });
    expect(catalogInitialValues(layout, fields, { ...loaded, organizationDefaults: { [PROVINCE]: "on" } }, starting)).toEqual({ country: "us" });
  });
  it("new repeating entries use the same precedence", () => {
    const applied = applyCatalog(layout, fields, { organizationDefaults: { [COUNTRY]: "mx" } });
    expect(newOccurrence(applied.layout.sections[0]!, applied.fields, { organizationDefaults: { [COUNTRY]: "mx" } }).values.country).toBe("mx");
  });
});

describe("refusal mapping (unavailable_options, m2)", () => {
  it("maps each entry to a field-level message by cause, with the code's message when no cause is given", () => {
    const problem = { title: "ORGANIZATION_OPTION_DISABLED", unavailable_options: [{ field_key: "country", field_option_id: id(3), reason: "ORGANIZATION_OPTION_DISABLED", cause: "DISABLED_BY_ORGANIZATION" }, { field_key: "addresses[2].province", field_option_id: id(11), reason: "ORGANIZATION_OPTION_DISABLED", cause: "INCOMPATIBLE_WITH_PARENT" }, { field_key: "legacy", field_option_id: id(1), reason: "ORGANIZATION_OPTION_DISABLED" }] };
    expect(unavailableOptionErrors(problem)).toEqual({
      country: "A selected option has been disabled by your organization; choose another option",
      "addresses[2].province": "A selected option does not fit the selected parent value; choose another option",
      legacy: "A selected option is no longer available",
    });
    setLanguageSource({ getLanguage: () => "fr", subscribe: () => () => undefined });
    expect(unavailableOptionErrors(problem).country).toMatch(/^Une option sélectionnée a été désactivée par votre organisation\s;\schoisissez une autre option$/);
    expect(unavailableOptionErrors({ unavailable_options: "nope" })).toEqual({});
  });
});

describe("strict locale-aware number input (§11 #44, AC-C14b-24)", () => {
  it("fr-CA: typing « 1 234,5 » hands on the invariant 1234.5; a stored value is shown with a comma and no grouping", () => {
    setActiveFormatting({ ...FALLBACK_SETTINGS, numberLocale: "fr-CA" });
    render(<Harness initial={{ count: "42.5" }} catalog={{}} />);
    const input = screen.getByRole("textbox", { name: "Count" });
    expect(input).toHaveValue("42,5");
    fireEvent.change(input, { target: { value: "1 234,5" } });
    expect(valuesOf().count).toBe("1234.5");
    expect(input).toHaveValue("1 234,5");
  });

  const AMBIGUOUS = "Count could be read as two different numbers; write it without a thousands separator, or with another digit after the decimal separator";
  const NOT_A_DECIMAL = "Count must be a number with at most four decimal places";

  /** Types into the Count (Decimal) input under a preset and returns the value handed on plus the validation of the record. */
  function typeNumber(locale: string, text: string) {
    setActiveFormatting({ ...FALLBACK_SETTINGS, numberLocale: locale });
    const view = render(<Harness initial={{}} catalog={{}} />);
    const input = screen.getByRole("textbox", { name: "Count" });
    fireEvent.change(input, { target: { value: text } });
    const value = valuesOf().count ?? "";
    const shown = (input as HTMLInputElement).value;
    view.unmount();
    return { value, shown, errors: validateValues(layout, fields, { count: value }) };
  }

  it("B-1: text the preset refuses is never handed on as an invariant number; submission is blocked with the right message", () => {
    const cases: Array<[string, string, string]> = [
      ["de-DE", "1.234", AMBIGUOUS], // one thousand two hundred thirty-four, never 1.234
      ["de-DE", "2.500", AMBIGUOUS], // never 2.5
      ["de-DE", "12.50", NOT_A_DECIMAL], // a misplaced group separator, never 12.5
      ["fr-CA", "1.5", NOT_A_DECIMAL], // the period is not a separator in fr-CA, never 1.5
      ["en-CA", "1.234", AMBIGUOUS], // exactly as designed: a lone separator before three digits is ambiguous
      ["en-CA", "1,234", AMBIGUOUS],
    ];
    for (const [locale, text, message] of cases) {
      const { value, shown, errors } = typeNumber(locale, text);
      expect(readUnparsedNumber(value), `${locale} ${text}`).toBeDefined();
      expect(/^-?\d{1,15}(\.\d{1,4})?$/.test(value), `${locale} ${text} must not look invariant`).toBe(false);
      expect(shown, `${locale} ${text} stays as typed`).toBe(text);
      expect(errors, `${locale} ${text}`).toEqual({ count: message });
    }
    expect(validateValues(layout, fields, { count: unparsedNumberValue("ambiguous", "1,234") }, "create", { applyRules: true, language: "fr" }).count).toMatch(/^Count peut être lu comme deux nombres différents/);
  });

  it("well-formed input in each preset is handed on as the invariant value (no-break and narrow no-break group spaces in French)", () => {
    const cases: Array<[string, string, string]> = [
      ["de-DE", "1.234,5", "1234.5"],
      ["de-DE", "2,5", "2.5"],
      ["fr-CA", "1\u00a0234,5", "1234.5"],
      ["fr-CA", "1\u202f234,5", "1234.5"],
      ["fr-CA", "1 234,5", "1234.5"],
      ["en-CA", "1,234.5", "1234.5"],
      ["en-CA", "1.2340", "1.2340"],
      ["en-CA", "0.234", "0.234"],
    ];
    for (const [locale, text, expected] of cases) {
      const { value, errors } = typeNumber(locale, text);
      expect(value, `${locale} ${text}`).toBe(expected);
      expect(errors, `${locale} ${text}`).toEqual({});
    }
  });
});

describe("after-load dependent rechecks follow the entry, not its position (N-14)", () => {
  it("a removed or reordered entry never receives another entry's recheck", () => {
    const COUNTRY_IN_ENTRY = "0199a2b3-c4d5-7e6f-8123-000000000021";
    const PROVINCE_IN_ENTRY = "0199a2b3-c4d5-7e6f-8123-000000000022";
    const GROUP = "0199a2b3-c4d5-7e6f-8123-000000000099";
    const entryFields: RendererField[] = [
      { ...fields[0]!, fieldDefinitionId: COUNTRY_IN_ENTRY, fieldKey: "entry_country", groupDefinitionId: GROUP },
      { ...fields[1]!, fieldDefinitionId: PROVINCE_IN_ENTRY, fieldKey: "entry_province", groupDefinitionId: GROUP },
    ];
    const repeating: FormLayout = {
      layoutSchemaVersion: 3,
      sourceLanguage: "en",
      title: "Addresses",
      sections: [
        {
          sectionKey: "addresses",
          gridColumns: 4,
          repeat: { groupDefinitionId: GROUP, minOccurrences: 0, maxOccurrences: 5, allowAdd: true, allowRemove: true, allowReorder: true },
          elements: [
            { kind: "field", fieldDefinitionId: COUNTRY_IN_ENTRY, control: "select", label: "Country", required: false, layout: { columnSpan: 2, startOnNewRow: false } },
            { kind: "field", fieldDefinitionId: PROVINCE_IN_ENTRY, control: "select", label: "Province", required: false, layout: { columnSpan: 2, startOnNewRow: false }, optionDependency: { parentFieldDefinitionId: COUNTRY_IN_ENTRY } },
          ],
        },
      ],
    };
    const infos = [{ groupDefinitionId: GROUP, groupKey: "addresses" }];
    let ready = false;
    let latest: GroupValueMap = {};
    function Live() {
      const [groups, setGroups] = useState<GroupValueMap>({
        addresses: [
          { formRecordGroupId: null, clientKey: "first", values: { entry_country: "ca", entry_province: "on" } },
          { formRecordGroupId: null, clientKey: "second", values: { entry_country: "us", entry_province: "on" } },
        ],
      });
      latest = groups;
      const catalog: RendererCatalog = ready ? { dependentChoices: { [PROVINCE_IN_ENTRY]: { ca: ["on", "qc"], us: ["ny"], mx: ["jal"] } } } : { dependentChoices: { [PROVINCE_IN_ENTRY]: { ca: ["on", "qc"], us: ["ny"] } } };
      return <FormRenderer layout={repeating} fields={entryFields} values={{}} groups={groups} groupInfos={infos} onGroupsChange={setGroups} catalog={catalog} breakpoint="desktop" onChange={() => undefined} />;
    }
    const view = render(<Live />);
    // Entry 1 changes its country to Mexico, whose provinces are not loaded yet: nothing is cleared meanwhile.
    const countries = screen.getAllByRole("combobox", { name: "Country" });
    fireEvent.keyDown(countries[0]!, { key: "ArrowDown" });
    fireEvent.click(screen.getByRole("option", { name: "Mexico" }));
    expect(latest.addresses!.map((entry) => entry.values.entry_province)).toEqual(["on", "on"]);
    // The changed entry is removed before the choices arrive. The remaining entry (now at index 0) holds a stored historical pair
    // (United States / Ontario) that a position-keyed recheck would have cleared; it must be kept.
    fireEvent.click(screen.getAllByRole("button", { name: /^Remove/ })[0]!);
    expect(latest.addresses!.map((entry) => entry.clientKey)).toEqual(["second"]);
    ready = true;
    view.rerender(<Live />);
    expect(latest.addresses!.map((entry) => [entry.clientKey, entry.values.entry_country, entry.values.entry_province])).toEqual([["second", "us", "on"]]);
  });
});

describe("organization-disabled form languages (OD-C14b-6, AC-C14b-17)", () => {
  const translated: FormLayout = { ...layout, titleTranslations: { fr: { text: "Adresse" }, es: { text: "Dirección" } } };
  it("removes disabled languages from new selections and keeps the source when nothing else is enabled", () => {
    expect(enabledFormLanguages(["en", "fr", "es"], new Set(["en", "fr"]), "en")).toEqual(["en", "fr"]);
    expect(enabledFormLanguages(["es"], new Set(["en"]), "es")).toEqual(["es"]);
    const { result } = renderHook(() => useFormDisplayLanguage(translated, { requested: "es", enabledLanguages: new Set(["en", "fr"]) }));
    expect(result.current.offered).toEqual(["en", "fr"]);
    expect(result.current.requestedHonoured).toBe(false);
    expect(result.current.language).toBe("en");
  });
});

describe("accessibility of the C14b states", () => {
  it("has no axe violations with disabled, historical, loading and unverified states, also at phone width (320 px)", async () => {
    const catalog: RendererCatalog = { ...loaded, disabledOptionKeys: { [COUNTRY]: ["mx"] }, pendingParentKeys: { [PROVINCE]: ["mx"] }, integrityUnverifiedTypes: ["FIELD_OPTION"] };
    for (const breakpoint of ["desktop", "phone"] as const) {
      const { container, unmount } = render(
        <main>
          <FormRenderer layout={layout} fields={fields} values={{ country: "mx", province: "jal", count: "3" }} catalog={catalog} breakpoint={breakpoint} onChange={() => undefined} />
        </main>,
      );
      expect(within(container).getAllByRole("combobox")).toHaveLength(2);
      await act(async () => {
        expect(await axeViolations(container)).toEqual([]);
      });
      unmount();
    }
  });
});
