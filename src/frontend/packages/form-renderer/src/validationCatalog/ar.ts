import type { ValidationTranslation } from "./types";

/**
 * Arabic (rendered right-to-left by the form region's `dir="rtl"`; no embedded direction controls). Counted nouns are avoided
 * ("the maximum number … is {count}") so one message reads correctly for every number. Status: Claude-drafted Development/Test
 * text; its human review before production stays with C19 (C-233 covers French only).
 */
export const ar: ValidationTranslation = {
  required: "الحقل «{label}» مطلوب",
  maxLength: "الحد الأقصى لعدد الأحرف في «{label}» هو {count}",
  minLength: "الحد الأدنى لعدد الأحرف في «{label}» هو {count}",
  pattern: "«{label}» لا يطابق التنسيق المطلوب",
  wholeNumber: "يجب أن يكون «{label}» عددًا صحيحًا",
  minimumValue: "يجب ألا تقل قيمة «{label}» عن {minimum}",
  maximumValue: "يجب ألا تزيد قيمة «{label}» عن {maximum}",
  decimal: "يجب أن يكون «{label}» رقمًا بأربع منازل عشرية على الأكثر",
  dateFormat: "يجب أن يكون «{label}» تاريخًا بالتنسيق YYYY-MM-DD",
  dateOnOrAfter: "يجب أن يكون «{label}» في {date} أو بعده",
  dateOnOrBefore: "يجب أن يكون «{label}» في {date} أو قبله",
  dateTime: "يجب أن يكون «{label}» تاريخًا ووقتًا",
  uuid: "يجب أن يكون «{label}» معرّف UUID مثل {example}",
  boolean: "يجب أن يكون «{label}» محددًا أو غير محدد",
  optionUnknown: "يجب أن يكون «{label}» أحد الخيارات المدرجة",
  optionUnavailable: "«{label}»: الخيار المحدد لم يعد متاحًا؛ اختر خيارًا آخر",
  optionDisabledByOrganization: "«{label}»: عطّلت مؤسستك الخيار المحدد؛ اختر خيارًا آخر",
  numberAmbiguous: "يمكن قراءة «{label}» كرقمين مختلفين؛ اكتبه دون فاصل الآلاف أو مع رقم إضافي بعد الفاصل العشري",
  dependentUnavailable: "«{label}»: الاختيار غير متاح للقيمة المختارة في «{parent}»؛ اختر خيارًا آخر",
  entriesMinimum: "الحد الأدنى لعدد الإدخالات في «{title}» هو {count}",
  entriesMaximum: "الحد الأقصى لعدد الإدخالات في «{title}» هو {count}",
  inEntry: "{message} (الإدخال {number})",
  dateTimeGap: "هذا الوقت غير موجود في {zone} في ذلك التاريخ (تُقدَّم الساعة). اختر وقتًا آخر.",
  dateTimeAmbiguous: "يتكرر هذا الوقت مرتين في {zone} في ذلك التاريخ (تُؤخَّر الساعة). اختر الوقت الذي تقصده.",
};
