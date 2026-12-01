/**
 * Form names on notification and welcome surfaces (Phase C14 §3.5, AC-C14-19). A form name is user-authored text in the form's own language:
 * it is never translated by the interface catalogs and is bidi-isolated wherever it appears. Today the name is shown unchanged;
 * the `formNameTranslations` map (§3.5) will be selected here, in one place, by the §4F chain and marked with its `lang`/`dir`.
 */
export function FormName({ name }: { name: string }) {
  return <bdi dir="auto">{name}</bdi>;
}

/** The form name for string-only contexts (accessible names, select option labels, document titles); unchanged today. */
export function formNameText(name: string): string {
  return name;
}
