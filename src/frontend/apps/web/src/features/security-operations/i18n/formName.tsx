/**
 * The one place this feature shows a FORM NAME (Phase C14 §3.5, AC-C14-19). Today the name is the business directory's current
 * name, shown unchanged and bidi-isolated (`<bdi dir="auto">`) because it is user-authored text that may be in any language or
 * script. When responses carry `formNameSourceLanguage` and `formNameTranslations`, the selection by the §4F chain and the
 * `lang`/`dir` of the text actually shown are added here, so every surface of this feature follows automatically.
 *
 * Surfaces: Security Home → Encryption coverage → each protection decision's form (`formDisplayName`).
 */
export function FormName({ name }: { name: string }) {
  return <bdi dir="auto">{name}</bdi>;
}

/** The form name for string-only contexts (accessible names, document titles). Unchanged today; see {@link FormName}. */
export function formNameText(name: string): string {
  return name;
}
