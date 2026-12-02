import { langAttributes, languageDirection, useRenderedLanguage } from "@enterpriseforms/i18n";
import { useText } from "./i18n";
import { selectionParts, type OptionSource } from "./options";
import type { FormTextResolver } from "./translations";
import type { RendererField } from "./validation";

/**
 * A stored dropdown value as marked text, for use outside a form region (history, conflict and restore screens; C14 minor 3):
 * each option label is form content marked with the language it is in (the resolver's choice, else `contentLanguage` — the
 * layout's source language), an unknown key is shown as stored (language unknown), and a "no longer available" notice is
 * interface text in the interface language. `describeSelection` stays the plain-string form.
 */
export function SelectionText({ element, field, value, text, contentLanguage }: { element: OptionSource | undefined; field: RendererField; value: string; text?: FormTextResolver | undefined; contentLanguage: string }) {
  const t = useText();
  const interfaceLanguage = useRenderedLanguage();
  const parts = selectionParts(element, field, value, text);
  return (
    <>
      {parts.map((part, index) => (
        <span key={part.optionKey}>
          {index > 0 ? ", " : null}
          {part.shown ? (
            <span {...langAttributes(part.shown.lang)}>{part.label}</span>
          ) : field.options.some((option) => option.optionKey === part.optionKey) ? (
            <span {...langAttributes(contentLanguage)}>{part.label}</span>
          ) : (
            <bdi lang="">{part.label}</bdi>
          )}
          {part.isActive ? null : (
            <>
              {" "}
              <span lang={interfaceLanguage} dir={languageDirection(interfaceLanguage)}>
                {t("formRenderer.choices.noLongerAvailable")}
              </span>
            </>
          )}
        </span>
      ))}
    </>
  );
}
