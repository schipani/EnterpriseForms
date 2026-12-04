import type { Catalog } from "@enterpriseforms/i18n";

/** Phase C16: interface text of nested repeating sections and cross-section field moves in the Form Designer (English source). */
export const en = {
  "designerNesting.inspector.nestIn": "Repeats inside",
  "designerNesting.inspector.nestNone": "Each record (not nested)",
  "designerNesting.inspector.nestEach": "Each entry of {name}",
  "designerNesting.inspector.nestHelp": "A nested section repeats inside every entry of the section you choose (at most {depth} levels). This is permanent once the section allows multiple entries.",
  "designerNesting.inspector.nestedIn": "Repeats inside each entry of {name}. This cannot change.",
  "designerNesting.notice.fieldScopeChanged": "{name} moved to {section}. It has no stored values, so nothing else changed.",
} as const satisfies Catalog;
