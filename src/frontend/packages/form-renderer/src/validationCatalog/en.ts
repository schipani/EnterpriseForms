/**
 * Built-in validation messages of the form renderer — source catalog (Phase C14 §3.4, CF-C14-1 resolved, AC-C14-23). These are
 * form presentation: they render in the **form display language** (any of the ten form languages), not the interface language.
 * Every other language file has exactly these keys and the same placeholders (parity test). A message is a string or a plural
 * object selected by `Intl.PluralRules` of its own language from `count`; any language may use either shape for a key whose
 * English source is plural, as long as it keeps `{count}`. `{label}`, `{title}` and `{parent}` are form texts already resolved in
 * the display language; numbers arrive formatted. Status: English source text.
 */
export const en = {
  required: "{label} is required",
  maxLength: { one: "{label} must be at most {count} character", other: "{label} must be at most {count} characters" },
  minLength: { one: "{label} must be at least {count} character", other: "{label} must be at least {count} characters" },
  pattern: "{label} does not match the required format",
  wholeNumber: "{label} must be a whole number",
  minimumValue: "{label} must be at least {minimum}",
  maximumValue: "{label} must be at most {maximum}",
  decimal: "{label} must be a number with at most four decimal places",
  dateFormat: "{label} must be a date in YYYY-MM-DD form",
  dateOnOrAfter: "{label} must be on or after {date}",
  dateOnOrBefore: "{label} must be on or before {date}",
  dateTime: "{label} must be a date and time",
  uuid: "{label} must be a UUID such as {example}",
  boolean: "{label} must be checked or unchecked",
  optionUnknown: "{label} must be one of the listed options",
  optionUnavailable: "{label}: the selected option is no longer available; choose another",
  optionDisabledByOrganization: "{label}: the selected option has been disabled by your organization; choose another",
  numberAmbiguous: "{label} could be read as two different numbers; write it without a thousands separator, or with another digit after the decimal separator",
  dependentUnavailable: "{label}: the selection is not available for the chosen {parent}; choose another",
  entriesMinimum: { one: "{title} needs at least {count} entry", other: "{title} needs at least {count} entries" },
  entriesMaximum: { one: "{title} allows at most {count} entry", other: "{title} allows at most {count} entries" },
  inEntry: "{message} (entry {number})",
  dateTimeGap: "That time does not exist in {zone} on that date (clocks move forward). Choose another time.",
  dateTimeAmbiguous: "That time happens twice in {zone} on that date (clocks move back). Choose which one you mean.",
} as const;
