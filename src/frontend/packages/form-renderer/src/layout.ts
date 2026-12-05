import { SUPPORTED_LANGUAGES } from "@enterpriseforms/i18n";
import { z } from "zod";
import { ruleConditionSchema, ruleShapeProblem } from "./rules";

/**
 * TypeScript mirror of the server layout contract (Application/FormDefinitions/Layout/FormLayout.cs; schema v1 and v2 read,
 * schema v3 read and written from Phase C14 - docs/dynamic-forms/layout-schema-v3.md).
 * The server remains authoritative: this schema exists so the designer and renderer can parse/produce the same
 * document and give early feedback. Unknown properties are rejected so nothing executable can ride along.
 */
/**
 * Placement on the four-column desktop grid. `columnStart` (FD-01, optional, additive to schema v2) pins the element to an
 * explicit desktop column so empty cells before it are preserved; an element without it flows from the current position
 * exactly as layouts always have. The server enforces the same bounds (`FormLayoutCodec.ParsePlacement`).
 */
const placement = z
  .object({ columnSpan: z.number().int().min(1).max(4), startOnNewRow: z.boolean(), columnStart: z.number().int().min(1).max(4).optional() })
  .strict()
  .refine((value) => value.columnStart === undefined || value.columnStart + value.columnSpan - 1 <= 4, "The field extends beyond the four-column grid");
/**
 * Zod v4 compatibility: int() now rejects unsafe integers (> MAX_SAFE_INTEGER). The designer's transient layout state
 * may hold large digits the user typed before finishing, so the two client-unbounded integer fields (minLength,
 * sortOrder) must accept any finite integer representation for client parsing. The server enforces 32-bit persistence.
 */
const jsInteger = () => z.number().refine((n) => Number.isInteger(n), "Expected integer");
const validation = z
  .object({
    minLength: jsInteger().refine((n) => n >= 0, "Expected nonnegative integer").optional(),
    maxLength: z.number().int().min(1).max(4000).optional(),
    pattern: z.string().max(200).optional(),
    minimum: z.number().optional(),
    maximum: z.number().optional(),
    minDate: z.string().regex(/^\d{4}-\d{2}-\d{2}$/).optional(),
    maxDate: z.string().regex(/^\d{4}-\d{2}-\d{2}$/).optional(),
  })
  .strict();
const upload = z
  .object({
    allowMultiple: z.boolean().optional(),
    maxFiles: z.number().int().min(1).max(100).optional(),
    maxFileSizeBytes: z.number().int().min(1).max(500 * 1024 * 1024).optional(),
    allowedContentTypes: z.array(z.string().max(100)).max(50).optional(),
  })
  .strict();

/**
 * BL-DOCSEC-01 DS-1 (§9.4): a File field's document-security settings (optional; absent means the pre-feature default: Secured and
 * Protected permitted, minimum and default Secured). Mirrors the server's layout validation; the Authority alone decides effective
 * levels. No Designer controls edit these yet (DS-2b); they round-trip unchanged.
 */
export const DOCUMENT_SECURITY_LEVELS = ["Secured", "Protected"] as const;
export type DocumentSecurityLevel = (typeof DOCUMENT_SECURITY_LEVELS)[number];
const documentSecurityRank = (level: DocumentSecurityLevel) => DOCUMENT_SECURITY_LEVELS.indexOf(level);
const documentSecurity = z
  .object({
    permittedDocumentSecurityLevels: z.array(z.enum(DOCUMENT_SECURITY_LEVELS)).min(1),
    minimumDocumentSecurityLevel: z.enum(DOCUMENT_SECURITY_LEVELS),
    defaultDocumentSecurityLevel: z.enum(DOCUMENT_SECURITY_LEVELS),
  })
  .strict()
  .refine((s) => new Set(s.permittedDocumentSecurityLevels).size === s.permittedDocumentSecurityLevels.length, "A permitted level is repeated")
  .refine((s) => s.permittedDocumentSecurityLevels.every((l) => documentSecurityRank(l) >= documentSecurityRank(s.minimumDocumentSecurityLevel)), "A permitted level is below the minimum")
  .refine((s) => s.permittedDocumentSecurityLevels.includes(s.defaultDocumentSecurityLevel), "The default level is not permitted");
export type DocumentSecuritySettings = z.infer<typeof documentSecurity>;

/** Published declaration of a field's classification and storage protection (ADR-PB-004); informational for the renderer. */
const protection = z.object({ classification: z.enum(["Public", "Internal", "Confidential", "Restricted"]), protectionMode: z.enum(["Standard", "ApplicationEncrypted"]) }).strict();

/**
 * Phase C14 (layout v3, §3.4): the ten form languages. A form's source language and every translation language is one of
 * these exact codes (case-sensitive); the interface language (English/French) is a separate concern.
 */
export const FORM_LANGUAGES = SUPPORTED_LANGUAGES;
export type FormLanguage = (typeof FORM_LANGUAGES)[number];
const formLanguage = z.enum(FORM_LANGUAGES);

export type TranslationTextProblem = "empty" | "tooLong" | "markup" | "invisible";

/**
 * Text rules of a translation (mirror of the server's `LayoutReader.RequirePlainText`): not empty or whitespace only, at most
 * the source limit, no `<`, no control character (Cc), no unpaired surrogate and no Unicode format character (Cf:
 * bidirectional controls and the like) except U+200C ZERO WIDTH NON-JOINER and U+200D ZERO WIDTH JOINER, which Arabic and
 * Devanagari text need. Direction comes from the language, never from embedded controls.
 * `allowAngleBrackets`: a title translation (layout title, section title), which may contain `<` and `>` (R-BF-10, owner
 * disposition 2026-12-01: preserve and escape); every other rule applies unchanged.
 */
export function translationTextProblem(text: string, maxLength: number, options?: { allowAngleBrackets?: boolean }): TranslationTextProblem | null {
  if (text.trim().length === 0) {
    return "empty";
  }
  if (text.length > maxLength) {
    return "tooLong";
  }
  if (!options?.allowAngleBrackets && text.includes("<")) {
    return "markup";
  }
  for (const character of text) {
    const code = character.codePointAt(0)!;
    if (code >= 0xd800 && code <= 0xdfff) {
      return "invisible"; // an unpaired surrogate
    }
    if (/\p{Cc}/u.test(character) || (/\p{Cf}/u.test(character) && code !== 0x200c && code !== 0x200d)) {
      return "invisible";
    }
  }
  return null;
}

/** One translated text `{ text, sourceDigest? }` (`sourceDigest`: SHA-256 of the NFC source text at translation time; designer metadata). */
const translatedText = (maxLength: number, allowAngleBrackets = false) =>
  z
    .object({
      text: z.string().refine((text) => translationTextProblem(text, maxLength, { allowAngleBrackets }) === null, "The translation is empty, too long or contains characters that are not allowed"),
      sourceDigest: z
        .string()
        .regex(/^[0-9a-f]{64}$/)
        .optional(),
    })
    .strict();
const textMap = (maxLength: number, allowAngleBrackets = false) => z.partialRecord(formLanguage, translatedText(maxLength, allowAngleBrackets));
const atLeastOne = (value: Record<string, unknown>) => Object.values(value).some((entry) => entry !== undefined);
const perLanguage = <T extends z.ZodRawShape>(shape: T) => z.partialRecord(formLanguage, z.object(shape).strict().refine(atLeastOne, "Each language needs at least one text"));

/** Option as published (snapshot): stable id and key, the label and order shown at publish time, and whether it was selectable. v3: its frozen translations. */
const optionSnapshot = z.object({ fieldOptionId: z.guid(), optionKey: z.string().regex(/^[a-z][a-z0-9_]{0,63}$/), label: z.string().max(200), sortOrder: jsInteger(), isActive: z.boolean(), translations: textMap(200).optional() }).strict();

const ruleSchema = ruleConditionSchema.refine((condition) => ruleShapeProblem(condition) === null, "The rule is nested too deeply or has too many conditions");

const safeText = (max: number) => z.string().max(max).refine((text) => !/[<>]/.test(text), "Angle brackets are not permitted in layout text");

/**
 * The layout title and section titles (R-BF-10, owner disposition 2026-12-01: preserve and escape): a title is derived from the
 * form name, which may contain `<` and `>`, and is kept verbatim. It is display text only, always rendered as text (React
 * escaping), never as markup. Accepted at every schema version, as on the server (a Stage A v1 section title is the form name).
 */
const titleText = (max: number) => z.string().max(max);

const optionKey = z.string().regex(/^[a-z][a-z0-9_]{0,63}$/);

/**
 * Dependent dropdown (Phase C3): this dropdown's choices are filtered by another dropdown's selection. Keys are the
 * immutable option keys of the two fields; a choice without an entry is available whatever the parent's value.
 */
const optionFilter = z
  .object({
    parentFieldDefinitionId: z.guid(),
    parentOptionKeysByOption: z.record(optionKey, z.array(optionKey).max(500)).refine((map) => Object.keys(map).length <= 500, "At most 500 options can be mapped"),
  })
  .strict();

/**
 * Catalogue-dependent dropdown (Phase C14b, additive to layout schema v3): this list-bound dropdown's choices are the children, in the
 * organization's list dependencies, of the option selected in the parent field. The server derives and enforces the allowed choices.
 */
const optionDependency = z.object({ parentFieldDefinitionId: z.guid() }).strict();

/**
 * "Allow multiple entries" (Phase C3): the section places a repeating group; its fields have one value per entry.
 * Phase C16 (additive, omitted when absent): `parentGroupDefinitionId` — the section repeats inside each entry of the section placing
 * that group (nested repeating sections, at most three levels); bounds apply per parent entry.
 */
const repeat = z
  .object({
    groupDefinitionId: z.guid(),
    minOccurrences: z.number().int().min(0).max(50),
    maxOccurrences: z.number().int().min(1).max(50),
    allowAdd: z.boolean(),
    allowRemove: z.boolean(),
    allowReorder: z.boolean(),
    parentGroupDefinitionId: z.guid().optional(),
  })
  .strict()
  .refine((value) => value.minOccurrences <= value.maxOccurrences, "The minimum number of entries cannot exceed the maximum")
  .refine((value) => value.allowAdd || value.minOccurrences >= 1, "When entries cannot be added, the section needs a minimum of at least one entry");

export const REPEAT_CEILING = 50;

/** Phase C16: the deepest nesting of repeating sections (a record-level section is level 1); equal to the server limit. */
export const MAX_GROUP_DEPTH = 3;

const fieldElement = z
  .object({
    kind: z.literal("field"),
    fieldDefinitionId: z.guid(),
    control: z.enum(["text", "textarea", "number", "decimal", "date", "dateTime", "guid", "checkbox", "select", "multiselect"]).default("text"),
    label: safeText(200).default(""),
    helpText: safeText(1000).optional(),
    /** Optional input hint shown inside empty text-like controls (presentation only; never a default value). */
    placeholder: safeText(200).optional(),
    required: z.boolean().default(false),
    layout: placement.default({ columnSpan: 4, startOnNewRow: false }),
    validation: validation.optional(),
    protection: protection.optional(),
    /** Dropdowns: the options as published (snapshot; the designer's draft does not carry it, publishing adds it). */
    options: z.array(optionSnapshot).max(500).optional(),
    /** Dropdowns: option keys pre-selected for a new record (a convenience, validated by the server; never a stored value by itself). */
    defaultOptionKeys: z.array(z.string().regex(/^[a-z][a-z0-9_]{0,63}$/)).max(100).optional(),
    /** Presentation only: false removes the field from the data-entry form. It is never an authorization decision. */
    showInForm: z.boolean().optional(),
    /** Enforced by the server on every user write. */
    readOnly: z.boolean().optional(),
    /** Opt-in: clear the stored value when a visibility rule hides the field (default: retain it). */
    clearWhenHidden: z.boolean().optional(),
    visibleWhen: ruleSchema.optional(),
    requiredWhen: ruleSchema.optional(),
    /** Dropdowns: choices filtered by another dropdown's selection (the server refuses combinations the filter does not allow). */
    optionFilter: optionFilter.optional(),
    /** v3 (Phase C14b): catalogue-dependent choices; the parent's selected option filters this list-bound dropdown (server-enforced). */
    optionDependency: optionDependency.optional(),
    /** v3: translations of the label, help text and placeholder, per form language. */
    translations: perLanguage({ label: translatedText(200).optional(), helpText: translatedText(1000).optional(), placeholder: translatedText(200).optional() }).optional(),
    /** v3 draft dropdowns: option-label translations keyed by the stable option id (a published version keeps them on its option snapshot). */
    optionTranslations: z
      .record(z.guid(), textMap(200))
      .refine((map) => Object.keys(map).length <= 500, "At most 500 options can carry translations")
      .optional(),
  })
  .strict();
const documentElement = z
  .object({
    kind: z.literal("documentCollection"),
    fieldDefinitionId: z.guid(),
    /** The server serializes the File control name; it is implied by the kind. */
    control: z.literal("fileUpload").optional(),
    label: safeText(200).default(""),
    helpText: safeText(1000).optional(),
    required: z.boolean().default(false),
    layout: placement.default({ columnSpan: 4, startOnNewRow: true }),
    validation: validation.optional(),
    upload: upload.optional(),
    protection: protection.optional(),
    documentSecurity: documentSecurity.optional(),
    /** v3: translations of the label and help text, per form language. */
    translations: perLanguage({ label: translatedText(200).optional(), helpText: translatedText(1000).optional() }).optional(),
  })
  .strict();
const relatedElement = z
  .object({
    kind: z.literal("relatedFormList"),
    formRelationshipDefinitionId: z.guid(),
    label: safeText(200).default(""),
    helpText: safeText(1000).optional(),
    layout: placement.default({ columnSpan: 4, startOnNewRow: true }),
    required: z.boolean().optional(),
    validation: validation.optional(),
    summaryFieldKeys: z.array(z.string().regex(/^[a-z][a-z0-9_]{0,63}$/)).max(6).default([]),
    /** v3: translations of the list label, per form language. */
    translations: perLanguage({ label: translatedText(200).optional() }).optional(),
  })
  .strict();

export const layoutElementSchema = z.discriminatedUnion("kind", [fieldElement, documentElement, relatedElement]);
export const layoutSectionSchema = z
  .object({
    sectionKey: z.string().regex(/^[a-z][a-z0-9_]{0,63}$/),
    title: titleText(200).optional(),
    /** Optional section description (C1 designer rebuild); omitted when absent so older layouts are unchanged. */
    description: safeText(1000).optional(),
    /** Present when the section allows multiple entries (omitted otherwise, so older layouts are unchanged). */
    repeat: repeat.optional(),
    gridColumns: z.literal(4).default(4),
    layout: z.object({ columnGap: z.enum(["small", "medium", "large"]).optional(), rowGap: z.enum(["small", "medium", "large"]).optional() }).strict().optional(),
    elements: z.array(layoutElementSchema).max(250),
    /** v3: translations of the section title and description, per form language (repeating sections included). */
    translations: perLanguage({ title: translatedText(200, true).optional(), description: translatedText(1000).optional() }).optional(),
  })
  .strict();
export const formLayoutSchema = z
  .object({
    /** Schema 1 (Stage A) and 2 (C1-C13) layouts are readable; from C14 the designer writes schema 3. */
    layoutSchemaVersion: z.union([z.literal(1), z.literal(2), z.literal(3)]),
    /** v3: the language of every source text in the layout (one of the ten form languages; `en` when absent). */
    sourceLanguage: formLanguage.optional(),
    title: titleText(200).default(""),
    /** v3: translations of the layout title, per form language. */
    titleTranslations: textMap(200, true).optional(),
    sections: z.array(layoutSectionSchema).min(1).max(50),
  })
  .strict()
  .superRefine((layout, context) => {
    const problem = translationPlacementProblem(layout);
    if (problem) {
      context.addIssue({ code: "custom", message: problem });
    }
  });

export type LayoutText = z.infer<ReturnType<typeof translatedText>>;
export type LayoutTextMap = Partial<Record<FormLanguage, LayoutText>>;
export type LayoutPlacement = z.infer<typeof placement>;
export type LayoutValidation = z.infer<typeof validation>;
export type LayoutUploadPolicy = z.infer<typeof upload>;
export type FieldElement = z.infer<typeof fieldElement>;
export type LayoutOptionFilter = z.infer<typeof optionFilter>;
export type LayoutOptionDependency = z.infer<typeof optionDependency>;
export type LayoutRepeat = z.infer<typeof repeat>;
export type DocumentElement = z.infer<typeof documentElement>;
export type RelatedElement = z.infer<typeof relatedElement>;
export type LayoutElement = z.infer<typeof layoutElementSchema>;
export type LayoutSection = z.infer<typeof layoutSectionSchema>;
export type FormLayout = z.infer<typeof formLayoutSchema>;

export function parseLayout(json: string): FormLayout {
  return formLayoutSchema.parse(JSON.parse(json));
}

export function tryParseLayout(json: string): { ok: true; layout: FormLayout } | { ok: false; error: string } {
  try {
    return { ok: true, layout: parseLayout(json) };
  } catch (error) {
    return { ok: false, error: error instanceof Error ? error.message : String(error) };
  }
}

/**
 * Deterministic serialization (stable key order) of a draft as layout schema v3 (Phase C14): `sourceLanguage` is always
 * written (`en` when absent), every text is NFC-normalized, translations of removed or empty source texts and translations in
 * the source language are pruned, empty translation maps are omitted and every translation map is written with ordinally
 * sorted keys, so the designer's "dirty" check is stable. The registered layout digest is computed only by the server.
 */
export function serializeLayout(layout: FormLayout): string {
  return JSON.stringify(formLayoutSchema.parse(canonicalDraft(layout)), null, 2);
}

type PerLanguageTexts<K extends string> = Partial<Record<FormLanguage, Partial<Record<K, LayoutText | undefined>>>>;

const ordinal = (a: string, b: string) => (a < b ? -1 : a > b ? 1 : 0);
const nfc = (text: string) => text.normalize("NFC");
const hasText = (text: string | undefined) => text !== undefined && text.trim().length > 0;

function cleanText(text: LayoutText): LayoutText {
  return text.sourceDigest ? { text: nfc(text.text), sourceDigest: text.sourceDigest } : { text: nfc(text.text) };
}

/** A language -> text map without the source language, NFC, sorted; undefined when empty or when its source text is absent. */
function cleanTextMap(map: LayoutTextMap | undefined, sourceLanguage: string, sourcePresent: boolean): LayoutTextMap | undefined {
  if (!map || !sourcePresent) {
    return undefined;
  }
  const entries = (Object.entries(map) as Array<[FormLanguage, LayoutText | undefined]>).filter((entry): entry is [FormLanguage, LayoutText] => entry[1] !== undefined && entry[0] !== sourceLanguage).sort(([a], [b]) => ordinal(a, b));
  return entries.length === 0 ? undefined : (Object.fromEntries(entries.map(([language, text]) => [language, cleanText(text)])) as LayoutTextMap);
}

/** Per-language text objects: only texts whose source text is present; languages without a text and the source language dropped. */
function cleanPerLanguage<K extends string>(map: PerLanguageTexts<K> | undefined, sourceLanguage: string, sources: Record<K, boolean>): PerLanguageTexts<K> | undefined {
  if (!map) {
    return undefined;
  }
  const result: PerLanguageTexts<K> = {};
  for (const language of (Object.keys(map) as FormLanguage[]).filter((code) => code !== sourceLanguage).sort(ordinal)) {
    const kept: Partial<Record<K, LayoutText>> = {};
    for (const name of Object.keys(sources) as K[]) {
      const text = map[language]?.[name];
      if (text !== undefined && sources[name]) {
        kept[name] = cleanText(text);
      }
    }
    if (Object.keys(kept).length > 0) {
      result[language] = kept;
    }
  }
  return Object.keys(result).length === 0 ? undefined : result;
}

/** A copy of `target` with `key` set to `value`, or without `key` when `value` is undefined (so absent properties stay absent). */
function withOptional<T extends object>(target: T, key: string, value: unknown): T {
  const next: Record<string, unknown> = { ...(target as Record<string, unknown>) };
  if (value === undefined) {
    delete next[key];
  } else {
    next[key] = value;
  }
  return next as T;
}

function canonicalElement(element: LayoutElement, sourceLanguage: string): LayoutElement {
  const label = nfc(element.label ?? "");
  const helpText = element.helpText === undefined ? undefined : nfc(element.helpText);
  if (element.kind === "field") {
    const placeholder = element.placeholder === undefined ? undefined : nfc(element.placeholder);
    let field: FieldElement = withOptional(withOptional({ ...element, label }, "helpText", helpText), "placeholder", placeholder);
    field = withOptional(field, "translations", cleanPerLanguage(element.translations, sourceLanguage, { label: hasText(label), helpText: hasText(helpText), placeholder: hasText(placeholder) }));
    const optionEntries = Object.keys(element.optionTranslations ?? {})
      .sort(ordinal)
      .flatMap((optionId) => {
        const map = cleanTextMap(element.optionTranslations![optionId], sourceLanguage, true);
        return map ? [[optionId, map] as const] : [];
      });
    field = withOptional(field, "optionTranslations", optionEntries.length > 0 ? Object.fromEntries(optionEntries) : undefined);
    if (field.options) {
      field = { ...field, options: field.options.map((option) => withOptional({ ...option, label: nfc(option.label) }, "translations", cleanTextMap(option.translations, sourceLanguage, hasText(option.label)))) };
    }
    return field;
  }
  if (element.kind === "documentCollection") {
    const documents: DocumentElement = withOptional({ ...element, label }, "helpText", helpText);
    return withOptional(documents, "translations", cleanPerLanguage(element.translations, sourceLanguage, { label: hasText(label), helpText: hasText(helpText) }));
  }
  const related: RelatedElement = withOptional({ ...element, label }, "helpText", helpText);
  return withOptional(related, "translations", cleanPerLanguage(element.translations, sourceLanguage, { label: hasText(label) }));
}

/**
 * The draft exactly as `serializeLayout` writes it, as an object: schema v3, `sourceLanguage` set, NFC texts, translations of
 * removed (absent or blank) source texts pruned (for example the help text was deleted), translations in the source language
 * dropped, translation maps sorted. Translations of an edited source text are kept: PG-036 flags them as source-changed through
 * their `sourceDigest`.
 */
export function canonicalDraft(layout: FormLayout): FormLayout {
  const sourceLanguage = layout.sourceLanguage ?? "en";
  const title = nfc(layout.title ?? "");
  const sections = layout.sections.map((section) => {
    const sectionTitle = section.title === undefined ? undefined : nfc(section.title);
    const description = section.description === undefined ? undefined : nfc(section.description);
    let next: LayoutSection = withOptional(withOptional({ ...section }, "title", sectionTitle), "description", description);
    next = withOptional(next, "translations", cleanPerLanguage(section.translations, sourceLanguage, { title: hasText(sectionTitle), description: hasText(description) }));
    return { ...next, elements: section.elements.map((element) => canonicalElement(element, sourceLanguage)) };
  });
  const result: FormLayout = { ...layout, layoutSchemaVersion: 3, sourceLanguage, title, sections };
  return withOptional(result, "titleTranslations", cleanTextMap(layout.titleTranslations, sourceLanguage, hasText(title)));
}

/** A new draft (schema v3) in the given source language (default `en`, OD-C14-13 A). */
export function emptyLayout(title: string, sourceLanguage: FormLanguage = "en"): FormLayout {
  return { layoutSchemaVersion: 3, sourceLanguage, title, sections: [{ sectionKey: "main", title, gridColumns: 4, elements: [] }] };
}

/**
 * Where translation properties may appear (server rules): only in schema v3, never in the layout's source language, and
 * option-label translations either on published option snapshot entries or in a draft's `optionTranslations`, not both.
 */
function translationPlacementProblem(layout: { layoutSchemaVersion: number; sourceLanguage?: string | undefined; titleTranslations?: object | undefined; sections: ReadonlyArray<{ translations?: object | undefined; elements: ReadonlyArray<object> }> }): string | null {
  const maps: object[] = [];
  const add = (map: unknown) => {
    if (map && typeof map === "object") {
      maps.push(map);
    }
  };
  add(layout.titleTranslations);
  for (const section of layout.sections) {
    add(section.translations);
    for (const element of section.elements as ReadonlyArray<{ translations?: object; optionTranslations?: Record<string, object>; options?: ReadonlyArray<{ translations?: object }> }>) {
      add(element.translations);
      const snapshot = (element.options ?? []).filter((option) => option.translations !== undefined);
      if (element.optionTranslations && snapshot.length > 0) {
        return "Option translations belong either to the published option snapshot or to the draft, not both";
      }
      Object.values(element.optionTranslations ?? {}).forEach(add);
      snapshot.forEach((option) => add(option.translations));
    }
  }
  if (layout.layoutSchemaVersion < 3) {
    return maps.length > 0 || layout.sourceLanguage !== undefined ? "Translations and a source language require layout schema version 3" : null;
  }
  const source = layout.sourceLanguage ?? "en";
  return maps.some((map) => Object.prototype.hasOwnProperty.call(map, source)) ? "A translation cannot be in the layout's source language" : null;
}

export const FIELD_DATA_TYPES = ["String", "Integer", "Decimal", "Date", "DateTime", "Guid", "Boolean", "Option", "File"] as const;
export type FieldDataType = (typeof FIELD_DATA_TYPES)[number];

/** Controls permitted per storage type (server rule in FormDesignerHandlers.ValidateLayout). */
export const CONTROLS_BY_TYPE: Record<FieldDataType, FieldElement["control"][]> = {
  String: ["text", "textarea"],
  Integer: ["number"],
  Decimal: ["decimal"],
  Date: ["date"],
  DateTime: ["dateTime"],
  Guid: ["guid"],
  Boolean: ["checkbox"],
  Option: ["select"],
  File: [],
};
