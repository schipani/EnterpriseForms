import type { ValidationTranslation } from "./types";

/** German. Status: Claude-drafted Development/Test text; its human review before production stays with C19 (C-233 covers French only). */
export const de: ValidationTranslation = {
  required: "{label} ist erforderlich",
  maxLength: "{label} darf höchstens {count} Zeichen enthalten",
  minLength: "{label} muss mindestens {count} Zeichen enthalten",
  pattern: "{label} entspricht nicht dem erforderlichen Format",
  wholeNumber: "{label} muss eine ganze Zahl sein",
  minimumValue: "{label} muss mindestens {minimum} sein",
  maximumValue: "{label} darf höchstens {maximum} sein",
  decimal: "{label} muss eine Zahl mit höchstens vier Nachkommastellen sein",
  dateFormat: "{label} muss ein Datum im Format JJJJ-MM-TT sein",
  dateOnOrAfter: "{label} muss am oder nach dem {date} liegen",
  dateOnOrBefore: "{label} muss am oder vor dem {date} liegen",
  dateTime: "{label} muss ein Datum mit Uhrzeit sein",
  uuid: "{label} muss eine UUID wie {example} sein",
  boolean: "{label} muss aktiviert oder deaktiviert sein",
  optionUnknown: "{label} muss eine der aufgeführten Optionen sein",
  optionUnavailable: "{label}: Die ausgewählte Option ist nicht mehr verfügbar; wählen Sie eine andere",
  optionDisabledByOrganization: "{label}: Die ausgewählte Option wurde von Ihrer Organisation deaktiviert; wählen Sie eine andere",
  numberAmbiguous: "{label} kann als zwei verschiedene Zahlen gelesen werden; schreiben Sie die Zahl ohne Tausendertrennzeichen oder mit einer weiteren Ziffer nach dem Dezimaltrennzeichen",
  dependentUnavailable: "{label}: Die Auswahl ist für den gewählten Wert von {parent} nicht verfügbar; wählen Sie eine andere",
  entriesMinimum: { one: "{title} benötigt mindestens {count} Eintrag", other: "{title} benötigt mindestens {count} Einträge" },
  entriesMaximum: { one: "{title} erlaubt höchstens {count} Eintrag", other: "{title} erlaubt höchstens {count} Einträge" },
  inEntry: "{message} (Eintrag {number})",
  dateTimeGap: "Diese Uhrzeit gibt es in {zone} an diesem Datum nicht (die Uhren werden vorgestellt). Wählen Sie eine andere Uhrzeit.",
  dateTimeAmbiguous: "Diese Uhrzeit kommt in {zone} an diesem Datum zweimal vor (die Uhren werden zurückgestellt). Wählen Sie aus, welche gemeint ist.",
};
