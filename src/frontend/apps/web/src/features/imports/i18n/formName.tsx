/**
 * Form-name display of the imports feature (C14 §3.5, AC-C14-05/19): the single switch point for every form name the feature shows.
 * Today it shows the catalog name as stored, bidi-isolated. Once L-BE-FORMS's `formNameTranslations` and name source language reach the
 * form responses, these select the translated name by the §4F chain and mark it with its `lang`/`dir`.
 */
export function FormName({ name }: { name: string }) {
  return <bdi dir="auto">{name}</bdi>;
}

/** The form name for string-only contexts (select option text, aria-label, document title, message parameters). */
export function formNameText(name: string): string {
  return name;
}
