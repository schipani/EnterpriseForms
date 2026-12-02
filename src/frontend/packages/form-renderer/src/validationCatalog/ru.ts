import type { ValidationTranslation } from "./types";

/** Russian (plural forms `one`/`few`/`many`/`other` from `Intl.PluralRules("ru")`). Status: Claude-drafted Development/Test text; its human review before production stays with C19 (C-233 covers French only). */
export const ru: ValidationTranslation = {
  required: "Поле «{label}» обязательно для заполнения",
  maxLength: { one: "Поле «{label}» должно содержать не более {count} символа", few: "Поле «{label}» должно содержать не более {count} символов", many: "Поле «{label}» должно содержать не более {count} символов", other: "Поле «{label}» должно содержать не более {count} символа" },
  minLength: { one: "Поле «{label}» должно содержать не менее {count} символа", few: "Поле «{label}» должно содержать не менее {count} символов", many: "Поле «{label}» должно содержать не менее {count} символов", other: "Поле «{label}» должно содержать не менее {count} символа" },
  pattern: "Поле «{label}» не соответствует требуемому формату",
  wholeNumber: "Поле «{label}» должно быть целым числом",
  minimumValue: "Значение поля «{label}» должно быть не меньше {minimum}",
  maximumValue: "Значение поля «{label}» должно быть не больше {maximum}",
  decimal: "Поле «{label}» должно быть числом не более чем с четырьмя знаками после запятой",
  dateFormat: "Поле «{label}» должно содержать дату в формате ГГГГ-ММ-ДД",
  dateOnOrAfter: "Дата в поле «{label}» должна быть не раньше {date}",
  dateOnOrBefore: "Дата в поле «{label}» должна быть не позже {date}",
  dateTime: "Поле «{label}» должно содержать дату и время",
  uuid: "Поле «{label}» должно содержать UUID, например {example}",
  boolean: "Поле «{label}» должно быть отмечено или не отмечено",
  optionUnknown: "Поле «{label}» должно содержать один из перечисленных вариантов",
  optionUnavailable: "«{label}»: выбранный вариант больше недоступен; выберите другой",
  optionDisabledByOrganization: "«{label}»: выбранный вариант отключён вашей организацией; выберите другой",
  numberAmbiguous: "«{label}» можно прочитать как два разных числа; запишите его без разделителя тысяч или с ещё одной цифрой после десятичного разделителя",
  dependentUnavailable: "«{label}»: выбранный вариант недоступен для значения поля «{parent}»; выберите другой",
  entriesMinimum: { one: "В разделе «{title}» нужна как минимум {count} запись", few: "В разделе «{title}» нужно как минимум {count} записи", many: "В разделе «{title}» нужно как минимум {count} записей", other: "В разделе «{title}» нужно как минимум {count} записи" },
  entriesMaximum: { one: "Раздел «{title}» допускает не более {count} записи", few: "Раздел «{title}» допускает не более {count} записей", many: "Раздел «{title}» допускает не более {count} записей", other: "Раздел «{title}» допускает не более {count} записи" },
  inEntry: "{message} (запись {number})",
  dateTimeGap: "Этого времени в {zone} в указанную дату не существует (часы переводятся вперёд). Выберите другое время.",
  dateTimeAmbiguous: "Это время в {zone} в указанную дату повторяется дважды (часы переводятся назад). Выберите, какое из них имеется в виду.",
};
