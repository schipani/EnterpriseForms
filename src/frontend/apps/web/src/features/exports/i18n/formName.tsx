/**
 * Form-name display of the exports feature (C14 §3.5, AC-C14-05/AC-C14-19): the single switch point for every form name this feature
 * shows. Today it shows the form's catalog name as stored, bidi-isolated. Once L-BE-FORMS's `formNameTranslations` /
 * `formNameSourceLanguage` contract lands, these select the translated name by the §4F chain and mark it with its actual `lang`/`dir`.
 * A form name is user-authored content: it is never looked up in a catalog.
 */
export function FormName({ name }: { name: string }) {
  return <bdi dir="auto">{name}</bdi>;
}

/** The form name for string-only contexts (option text, aria-label, document title, message parameters). */
export function formNameText(name: string): string {
  return name;
}
