export { FormsPage } from "./pages/FormsPage";
export { NewFormPage } from "./pages/NewFormPage";
export { FormDetailsPage } from "./pages/FormDetailsPage";
export { SourceLanguageSelect, languageChoicesFrom, type LanguageChoice } from "./components/SourceLanguageSelect";
/**
 * Phase C14 §3.5: the one form-name display helper. Every feature that shows a form's catalog name or description outside the
 * form region renders it with `FormName` (or `formNameText` / `useFormNameText` where only plain text fits).
 */
export { FORM_NAME_SLOT, FormName, FormNameMessage, childFormNameSource, fallbackChain, formNameText, resolveFormDescription, resolveFormName, shownTextAttributes, useFormNameText, usePreferenceLanguage, type ChildFormNameCarrier, type FormNameSource, type FormNameTranslation, type ShownFormText } from "./formName";
