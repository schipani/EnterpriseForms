/**
 * Form-name display of the sharing feature (C14 §3.5, AC-C14-05/AC-C14-19): the single switch point for every form name this feature
 * shows. Today it shows the catalog name as stored, bidi-isolated; once L-BE-FORMS's `formNameTranslations` contract lands it will
 * select the translated name by the §4F chain and mark it with its actual `lang`/`dir`. A form name is user-authored text and never
 * passes through the interface catalogs.
 */
export function FormName({ name }: { name: string }) {
  return <bdi dir="auto">{name}</bdi>;
}

/** The form name for string-only contexts (aria labels, option text, document titles, message parameters). */
export function formNameText(name: string): string {
  return name;
}
