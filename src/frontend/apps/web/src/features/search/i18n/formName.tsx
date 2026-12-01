/**
 * Form-name display of the search feature (Phase C14 §3.5, AC-C14-05/AC-C14-19). The selection is the web application's one §4F
 * selection (`selectFormName` of the support feature); this module only keeps the feature's import path and names.
 */
export { FormNameFromParts as FormName, formNameOption, formNameTextFromParts as formNameText, selectShownFormName as selectFormName, withElement, type FormNameTranslations, type ShownFormName } from "../../support";

/** A form name as a response carries it: the catalog name, its source language and its translations (both optional). */
export type FormNameSource = {
  readonly name: string;
  readonly sourceLanguage?: string | null | undefined;
  readonly translations?: Readonly<Record<string, { readonly formDefinitionName: string } | null | undefined>> | null | undefined;
};
