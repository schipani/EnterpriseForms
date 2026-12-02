import type { ValidationTranslation } from "./types";

/** Spanish. Status: Claude-drafted Development/Test text; its human review before production stays with C19 (C-233 covers French only). */
export const es: ValidationTranslation = {
  required: "{label} es obligatorio",
  maxLength: { one: "{label} debe tener como máximo {count} carácter", other: "{label} debe tener como máximo {count} caracteres" },
  minLength: { one: "{label} debe tener al menos {count} carácter", other: "{label} debe tener al menos {count} caracteres" },
  pattern: "{label} no tiene el formato requerido",
  wholeNumber: "{label} debe ser un número entero",
  minimumValue: "{label} debe ser como mínimo {minimum}",
  maximumValue: "{label} debe ser como máximo {maximum}",
  decimal: "{label} debe ser un número con cuatro decimales como máximo",
  dateFormat: "{label} debe ser una fecha con el formato AAAA-MM-DD",
  dateOnOrAfter: "{label} debe ser igual o posterior a {date}",
  dateOnOrBefore: "{label} debe ser igual o anterior a {date}",
  dateTime: "{label} debe ser una fecha y hora",
  uuid: "{label} debe ser un UUID como {example}",
  boolean: "{label} debe estar marcado o desmarcado",
  optionUnknown: "{label} debe ser una de las opciones de la lista",
  optionUnavailable: "{label}: la opción seleccionada ya no está disponible; elija otra",
  optionDisabledByOrganization: "{label}: su organización desactivó la opción seleccionada; elija otra",
  numberAmbiguous: "{label} puede leerse como dos números distintos; escríbalo sin separador de miles o con otra cifra después del separador decimal",
  dependentUnavailable: "{label}: la selección no está disponible para el valor elegido en {parent}; elija otra",
  entriesMinimum: { one: "{title} necesita al menos {count} entrada", other: "{title} necesita al menos {count} entradas" },
  entriesMaximum: { one: "{title} admite como máximo {count} entrada", other: "{title} admite como máximo {count} entradas" },
  inEntry: "{message} (entrada {number})",
  dateTimeGap: "Esa hora no existe en {zone} en esa fecha (se adelantan los relojes). Elija otra hora.",
  dateTimeAmbiguous: "Esa hora ocurre dos veces en {zone} en esa fecha (se atrasan los relojes). Elija a cuál se refiere.",
};
