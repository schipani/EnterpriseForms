/**
 * Form-name display of the jobs feature (Phase C14 §3.5, AC-C14-05/19): the single switch point for every form name this feature shows.
 * Today the form's catalog name is shown as stored, bidi-isolated. Once L-BE-FORMS's contract (`formNameTranslations`, name source
 * language) lands, this selects the translated name by the §4F chain and marks it with its actual `lang`/`dir`.
 *
 * No jobs surface shows a form name today (import and export job responses carry form ids only); new surfaces must use these helpers.
 */
export function FormName({ name }: { name: string }) {
  return <bdi dir="auto">{name}</bdi>;
}

/** The form name for string-only contexts (document title, aria-label, option text, catalog parameters). */
export function formNameText(name: string): string {
  return name;
}
