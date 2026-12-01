/**
 * Form-name display for the audit feature (Phase C14 §3.5, AC-C14-05/AC-C14-19): the single switch point for every form name the
 * audit feature shows. Today the response carries only the form's catalog name (`formDisplayName`, in its name source language), so
 * the name is shown unchanged and bidi-isolated. When the L-BE-FORMS contract (`formNameTranslations`, name source language) lands,
 * this selects the translated name by the §4F chain and marks it with the `lang`/`dir` of the language actually shown.
 */
export function FormName({ name }: { name: string }) {
  return <bdi dir="auto">{name}</bdi>;
}

/** The form name for string-only contexts (document titles, aria-labels, catalog parameters). Unchanged today; see `FormName`. */
export function formNameText(name: string): string {
  return name;
}
