import type { FieldSearchCapabilitiesResponse } from "@enterpriseforms/api-client";
import { render, screen, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { AdvancedFieldSearch } from "./AdvancedFieldSearch";

/**
 * Phase C14 AC-C14-09 (client part) for the search builder (PG-015 Advanced Search): the builder shows exactly the texts of the
 * server's authorized capability projection — the approved fields' labels, their option labels and the labels of the fields that
 * cannot be searched — and nothing else: no translation, no language, no count of anything that projection does not contain, and no
 * `sourceDigest`. It never reconstructs labels from another source (a layout, a translation map, another form version): the feature's
 * source imports none of the layout or translation readers.
 */

const FORM = "0199a2b3-c4d5-7e6f-8123-456789abcdf9";
const GIVEN = "0199a2b3-c4d5-7e6f-8123-456789abcde1";
const STATUS = "0199a2b3-c4d5-7e6f-8123-456789abcde2";
const NOTES = "0199a2b3-c4d5-7e6f-8123-456789abcde9";
const OPEN = "0199a2b3-c4d5-7e6f-8123-456789abcd11";
const CLOSED = "0199a2b3-c4d5-7e6f-8123-456789abcd12";

/** The projection as the server sends it: one label per field and option (already chosen by the server), never a translation map. */
const capabilities: FieldSearchCapabilitiesResponse = {
  formDefinitionId: FORM,
  fieldValueSearchAvailable: true,
  unavailableReasonCode: null,
  maximumConditions: 5,
  conditionJoin: "And",
  policyRevision: 7,
  fields: [
    { fieldDefinitionId: GIVEN, displayLabel: "Prénom", valueType: "String", operators: ["equals"], options: [], minimumTextLength: 3, maximumTextLength: 200, inCurrentVersion: true },
    {
      fieldDefinitionId: STATUS,
      displayLabel: "Case status",
      valueType: "Option",
      operators: ["equals"],
      options: [
        { fieldOptionId: OPEN, displayText: "Open" },
        { fieldOptionId: CLOSED, displayText: "Closed" },
      ],
      minimumTextLength: null,
      maximumTextLength: null,
      inCurrentVersion: true,
    },
  ],
  notSearchableFields: [{ fieldDefinitionId: NOTES, displayLabel: "Case notes", reasonCode: "ENCRYPTED" }],
};

/** Texts the projection does not contain (translations and languages of other elements, other forms, digests). */
const FOREIGN = ["Geheimnis", "Secreto", "الاسم الأول", "Nom de famille", "Ouvert", "Fermé", "Français", "Deutsch", "Español", "العربية", "sourceDigest", "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad"];

const FORM_LANGUAGES = ["fr", "es", "it", "zh-Hans", "de", "pt", "ar", "hi", "ru"];

function expectOnlyProjectionTexts(container: HTMLElement) {
  const html = container.innerHTML;
  for (const foreign of FOREIGN) {
    expect(html, `"${foreign}" is not in the authorized projection`).not.toContain(foreign);
  }
  // No language is asserted that the projection does not state: the projection carries no language, so the builder marks nothing
  // with a form language (interface text may carry the interface language).
  const marked = [...container.querySelectorAll("[lang]")].map((element) => element.getAttribute("lang") ?? "");
  expect(marked.filter((lang) => FORM_LANGUAGES.includes(lang)), "form-language marking the projection does not state").toEqual([]);
}

beforeEach(() => {
  // Radix Select needs these in jsdom.
  Element.prototype.hasPointerCapture = () => false;
  Element.prototype.setPointerCapture = () => undefined;
  Element.prototype.releasePointerCapture = () => undefined;
  Element.prototype.scrollIntoView = () => undefined;
});

describe("search builder shows only the authorized projection (AC-C14-09)", () => {
  it("offers exactly the projection's fields and option labels, and lists exactly its not-searchable fields", async () => {
    const user = userEvent.setup();
    const { container } = render(<AdvancedFieldSearch formSelected capabilities={capabilities} defaultExpanded onSearch={vi.fn()} />);
    const condition = screen.getByRole("group", { name: "Condition 1" });

    await user.click(within(condition).getByRole("combobox", { name: "Field" }));
    expect((await screen.findAllByRole("option")).map((option) => option.textContent)).toEqual(["Prénom", "Case status"]);
    await user.click(screen.getByRole("option", { name: "Case status" }));

    // Operators come from the projection too; the value choices are exactly the projection's option labels.
    await user.click(within(condition).getByRole("combobox", { name: "Condition" }));
    await user.click((await screen.findAllByRole("option"))[0]!);
    await user.click(within(condition).getByRole("combobox", { name: "Value" }));
    expect((await screen.findAllByRole("option")).map((option) => option.textContent)).toEqual(["Open", "Closed"]);
    await user.keyboard("{Escape}");

    // Not-searchable fields: exactly the projection's labels, each bidi-isolated, no count of anything else.
    const isolated = [...container.querySelectorAll("p bdi")].map((element) => element.textContent);
    expect(isolated).toEqual(["Case notes"]);
    expectOnlyProjectionTexts(document.body);
  });

  it("a field kept only from an earlier version is named by the projection's label, inside the interface message", async () => {
    const user = userEvent.setup();
    const retained: FieldSearchCapabilitiesResponse = { ...capabilities, fields: [{ ...capabilities.fields[0]!, inCurrentVersion: false }], notSearchableFields: [] };
    render(<AdvancedFieldSearch formSelected capabilities={retained} defaultExpanded onSearch={vi.fn()} />);
    await user.click(within(screen.getByRole("group", { name: "Condition 1" })).getByRole("combobox", { name: "Field" }));
    const options = await screen.findAllByRole("option");
    expect(options).toHaveLength(1);
    expect(options[0]!.textContent).toContain("Prénom");
    expectOnlyProjectionTexts(document.body);
  });

  it("an empty projection shows no field, language or count (nothing guessed)", () => {
    const { container } = render(<AdvancedFieldSearch formSelected capabilities={{ ...capabilities, fields: [], notSearchableFields: [] }} defaultExpanded onSearch={vi.fn()} />);
    expect(container.querySelectorAll("bdi")).toHaveLength(0);
    expect(within(screen.getByRole("group", { name: "Condition 1" })).getByRole("combobox", { name: "Field" })).toBeDisabled();
    expectOnlyProjectionTexts(container);
  });

  it("the search feature never reads a layout, a translation map or a source digest (no client-side reconstruction)", () => {
    // Every source of the search feature (components, pages, the feature entry), as text; interface-text catalogs excluded.
    const all = import.meta.glob<string>(["../**/*.ts", "../**/*.tsx", "!../**/*.test.ts", "!../**/*.test.tsx", "!../i18n/**"], { query: "?raw", import: "default", eager: true });
    const sources = Object.entries(all);
    expect(sources.length).toBeGreaterThan(5);
    const forbidden = /\b(?:parseLayout|tryParseLayout|createFormText|pickText|offeredFormLanguages|translatableTexts|optionTranslationsOf|layoutJson|titleTranslations|optionTranslations|sourceDigest)\b/;
    const offending = sources.filter(([, source]) => forbidden.test(source)).map(([path]) => path);
    expect(offending, "search sources that read layouts, translations or digests").toEqual([]);
  });
});
