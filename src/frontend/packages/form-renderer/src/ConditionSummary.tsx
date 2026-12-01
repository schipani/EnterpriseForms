import { langAttributes, languageDirection, useRenderedLanguage } from "@enterpriseforms/i18n";
import { Fragment } from "react";
import { describeConditionParts, type RuleCondition, type RuleField } from "./rules";
import type { ShownText } from "./translations";

/**
 * A rule summary as an element (Phase C14, R-WEB1-3): the wording (operators, "and", "or", "not") is in the rendered interface
 * language — the element carries that `lang` — and each field name and option label is form content, marked with the language it
 * is actually in. By default field names and option labels are the designer catalog texts in the form's source language
 * (`contentLanguage`); `fieldLabel` can supply a field's label in another language (for example the form display language),
 * which is then marked with its own `lang`/`dir`.
 */
export function ConditionSummary({
  condition,
  fieldsById,
  optionLabel,
  contentLanguage,
  fieldLabel,
  className,
  ...rest
}: {
  condition: RuleCondition;
  fieldsById: ReadonlyMap<string, RuleField & { fieldDisplayName?: string }>;
  optionLabel?: ((fieldId: string, key: string) => string) | undefined;
  /** Language of the catalog field names and option labels (the form's source language). */
  contentLanguage: string;
  fieldLabel?: ((fieldDefinitionId: string) => ShownText | null | undefined) | undefined;
  className?: string | undefined;
  "data-testid"?: string | undefined;
}) {
  const interfaceLanguage = useRenderedLanguage();
  const parts = describeConditionParts(condition, fieldsById, optionLabel);
  const mark = (text: string, lang: string) => (lang === interfaceLanguage ? text : <span {...langAttributes(lang)}>{text}</span>);
  return (
    <span className={className} lang={interfaceLanguage} dir={languageDirection(interfaceLanguage)} data-testid={rest["data-testid"]}>
      {parts.map((part, index) => {
        if (part.kind === "interface") {
          return <Fragment key={index}>{part.text}</Fragment>;
        }
        const shown = part.kind === "field" && part.fieldDefinitionId ? fieldLabel?.(part.fieldDefinitionId) : null;
        return <Fragment key={index}>{shown ? mark(shown.text, shown.lang) : mark(part.text, contentLanguage)}</Fragment>;
      })}
    </span>
  );
}
