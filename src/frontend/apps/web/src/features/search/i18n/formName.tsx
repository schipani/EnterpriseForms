import { Fragment, type ReactNode } from "react";

/**
 * Form-name display of the search feature (Phase C14 §3.5, AC-C14-05/19): the single switch point for every form name this
 * feature shows outside the form region. Today it shows the catalog name as stored, bidi-isolated; once L-BE-FORMS's contract
 * (`formNameTranslations`, name source language) lands it selects the text by the §4F chain and marks it with its `lang`/`dir`.
 * A form name is user-authored content: it is never translated by the interface catalogs.
 */
export function FormName({ name }: { name: string }) {
  return <bdi dir="auto">{name}</bdi>;
}

/** The form name for string-only contexts (document titles, `aria-label`, select option text, catalog parameters). */
export function formNameText(name: string): string {
  return name;
}

/**
 * Renders a translated message in which one placeholder is an element (a form name or a field label that needs its own
 * `<bdi>` / `lang` marking). Call `t(key, { form: "{form}", … })` so the placeholder survives interpolation, then pass the
 * resulting text here with the placeholder name and the element.
 */
export function withElement(text: string, placeholder: string, element: ReactNode): ReactNode {
  const token = `{${placeholder}}`;
  const index = text.indexOf(token);
  if (index < 0) {
    return text;
  }
  return (
    <>
      {text.slice(0, index)}
      <Fragment key="element">{element}</Fragment>
      {text.slice(index + token.length)}
    </>
  );
}
