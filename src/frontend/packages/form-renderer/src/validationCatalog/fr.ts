import type { ValidationTranslation } from "./types";

/** French (Canadian conventions). Status: Claude-drafted Development/Test text, AI-reviewed with automated checks (C-233), not human-certified. */
export const fr: ValidationTranslation = {
  required: "{label} est obligatoire",
  maxLength: { one: "{label} doit comporter au plus {count} caractère", other: "{label} doit comporter au plus {count} caractères" },
  minLength: { one: "{label} doit comporter au moins {count} caractère", other: "{label} doit comporter au moins {count} caractères" },
  pattern: "{label} ne respecte pas le format requis",
  wholeNumber: "{label} doit être un nombre entier",
  minimumValue: "{label} doit être supérieur ou égal à {minimum}",
  maximumValue: "{label} doit être inférieur ou égal à {maximum}",
  decimal: "{label} doit être un nombre comportant au plus quatre décimales",
  dateFormat: "{label} doit être une date au format AAAA-MM-JJ",
  dateOnOrAfter: "{label} doit être le {date} ou une date ultérieure",
  dateOnOrBefore: "{label} doit être le {date} ou une date antérieure",
  dateTime: "{label} doit être une date et une heure",
  uuid: "{label} doit être un UUID comme {example}",
  boolean: "{label} doit être coché ou décoché",
  optionUnknown: "{label} doit être l'une des options proposées",
  optionUnavailable: "{label}\u00a0: l'option choisie n'est plus disponible\u202f; choisissez-en une autre",
  optionDisabledByOrganization: "{label} : l'option choisie a été désactivée par votre organisation ; choisissez-en une autre",
  numberAmbiguous: "{label} peut être lu comme deux nombres différents ; écrivez-le sans séparateur des milliers, ou avec un chiffre de plus après le séparateur décimal",
  dependentUnavailable: "{label}\u00a0: la sélection n'est pas offerte pour la valeur choisie dans {parent}\u202f; choisissez-en une autre",
  entriesMinimum: { one: "{title} exige au moins {count} entrée", other: "{title} exige au moins {count} entrées" },
  entriesMaximum: { one: "{title} permet au plus {count} entrée", other: "{title} permet au plus {count} entrées" },
  inEntry: "{message} (entrée {number})",
  dateTimeGap: "Cette heure n'existe pas dans le fuseau {zone} à cette date (on avance l'heure). Choisissez une autre heure.",
  dateTimeAmbiguous: "Cette heure survient deux fois dans le fuseau {zone} à cette date (on recule l'heure). Choisissez celle que vous voulez dire.",
};
