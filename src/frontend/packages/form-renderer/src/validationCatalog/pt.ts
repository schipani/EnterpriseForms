import type { ValidationTranslation } from "./types";

/** Portuguese. Status: Claude-drafted Development/Test text; its human review before production stays with C19 (C-233 covers French only). */
export const pt: ValidationTranslation = {
  required: "{label} é obrigatório",
  maxLength: { one: "{label} deve ter no máximo {count} caractere", other: "{label} deve ter no máximo {count} caracteres" },
  minLength: { one: "{label} deve ter pelo menos {count} caractere", other: "{label} deve ter pelo menos {count} caracteres" },
  pattern: "{label} não corresponde ao formato exigido",
  wholeNumber: "{label} deve ser um número inteiro",
  minimumValue: "{label} deve ser no mínimo {minimum}",
  maximumValue: "{label} deve ser no máximo {maximum}",
  decimal: "{label} deve ser um número com no máximo quatro casas decimais",
  dateFormat: "{label} deve ser uma data no formato AAAA-MM-DD",
  dateOnOrAfter: "{label} deve ser igual ou posterior a {date}",
  dateOnOrBefore: "{label} deve ser igual ou anterior a {date}",
  dateTime: "{label} deve ser uma data e hora",
  uuid: "{label} deve ser um UUID como {example}",
  boolean: "{label} deve estar marcado ou desmarcado",
  optionUnknown: "{label} deve ser uma das opções listadas",
  optionUnavailable: "{label}: a opção selecionada já não está disponível; escolha outra",
  optionDisabledByOrganization: "{label}: a opção selecionada foi desativada pela sua organização; escolha outra",
  numberAmbiguous: "{label} pode ser lido como dois números diferentes; escreva-o sem separador de milhares ou com mais um algarismo depois do separador decimal",
  dependentUnavailable: "{label}: a seleção não está disponível para o valor escolhido em {parent}; escolha outra",
  entriesMinimum: { one: "{title} precisa de pelo menos {count} entrada", other: "{title} precisa de pelo menos {count} entradas" },
  entriesMaximum: { one: "{title} permite no máximo {count} entrada", other: "{title} permite no máximo {count} entradas" },
  inEntry: "{message} (entrada {number})",
  dateTimeGap: "Esse horário não existe em {zone} nessa data (os relógios são adiantados). Escolha outro horário.",
  dateTimeAmbiguous: "Esse horário ocorre duas vezes em {zone} nessa data (os relógios são atrasados). Escolha a qual se refere.",
};
