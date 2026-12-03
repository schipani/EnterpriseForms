import type { ValidationTranslation } from "./types";

/** Italian. Status: Claude-drafted Development/Test text; its human review before production stays with C19 (C-233 covers French only). */
export const it: ValidationTranslation = {
  required: "{label} è obbligatorio",
  maxLength: { one: "{label} deve contenere al massimo {count} carattere", other: "{label} deve contenere al massimo {count} caratteri" },
  minLength: { one: "{label} deve contenere almeno {count} carattere", other: "{label} deve contenere almeno {count} caratteri" },
  pattern: "{label} non corrisponde al formato richiesto",
  wholeNumber: "{label} deve essere un numero intero",
  minimumValue: "{label} deve essere almeno {minimum}",
  maximumValue: "{label} deve essere al massimo {maximum}",
  decimal: "{label} deve essere un numero con al massimo quattro decimali",
  dateFormat: "{label} deve essere una data nel formato AAAA-MM-GG",
  dateOnOrAfter: "{label} deve essere uguale o successiva a {date}",
  dateOnOrBefore: "{label} deve essere uguale o precedente a {date}",
  dateTime: "{label} deve essere una data e un'ora",
  uuid: "{label} deve essere un UUID come {example}",
  boolean: "{label} deve essere selezionato o deselezionato",
  optionUnknown: "{label} deve essere una delle opzioni elencate",
  optionUnavailable: "{label}: l'opzione selezionata non è più disponibile; sceglierne un'altra",
  optionDisabledByOrganization: "{label}: l'opzione selezionata è stata disattivata dall'organizzazione; sceglierne un'altra",
  numberAmbiguous: "{label} può essere letto come due numeri diversi; scriverlo senza separatore delle migliaia o con un'altra cifra dopo il separatore decimale",
  dependentUnavailable: "{label}: la selezione non è disponibile per il valore scelto in {parent}; sceglierne un'altra",
  entriesMinimum: { one: "{title} richiede almeno {count} voce", other: "{title} richiede almeno {count} voci" },
  entriesMaximum: { one: "{title} consente al massimo {count} voce", other: "{title} consente al massimo {count} voci" },
  inEntry: "{message} (voce {number})",
  dateTimeGap: "Quest'ora non esiste in {zone} in quella data (gli orologi vanno avanti). Scegliere un'altra ora.",
  dateTimeAmbiguous: "Quest'ora si ripete due volte in {zone} in quella data (gli orologi tornano indietro). Scegliere quale si intende.",
};
