import type { ValidationTranslation } from "./types";

/** Simplified Chinese. Status: Claude-drafted Development/Test text; its human review before production stays with C19 (C-233 covers French only). */
export const zhHans: ValidationTranslation = {
  required: "{label}为必填项",
  maxLength: "{label}最多 {count} 个字符",
  minLength: "{label}至少 {count} 个字符",
  pattern: "{label}不符合要求的格式",
  wholeNumber: "{label}必须是整数",
  minimumValue: "{label}不能小于 {minimum}",
  maximumValue: "{label}不能大于 {maximum}",
  decimal: "{label}必须是最多四位小数的数字",
  dateFormat: "{label}必须是 YYYY-MM-DD 格式的日期",
  dateOnOrAfter: "{label}必须在 {date} 或之后",
  dateOnOrBefore: "{label}必须在 {date} 或之前",
  dateTime: "{label}必须是日期和时间",
  uuid: "{label}必须是 UUID，例如 {example}",
  boolean: "{label}必须为选中或未选中",
  optionUnknown: "{label}必须是列出的选项之一",
  optionUnavailable: "{label}：所选选项已不可用，请选择其他选项",
  optionDisabledByOrganization: "{label}：所选选项已被您的组织停用，请选择其他选项",
  numberAmbiguous: "{label}可能被理解为两个不同的数字；请不使用千位分隔符书写，或在小数分隔符后再加一位数字",
  dependentUnavailable: "{label}：所选内容不适用于所选的{parent}，请选择其他选项",
  entriesMinimum: "{title}至少需要 {count} 个条目",
  entriesMaximum: "{title}最多允许 {count} 个条目",
  inEntry: "{message}（第 {number} 个条目）",
  dateTimeGap: "该日期在 {zone} 不存在此时间（时钟拨快）。请选择其他时间。",
  dateTimeAmbiguous: "该日期在 {zone} 此时间出现两次（时钟拨慢）。请选择您指的是哪一个。",
};
