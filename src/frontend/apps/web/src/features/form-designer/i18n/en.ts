import type { Catalog } from "@enterpriseforms/i18n";
import { designerEn } from "./designer.en";
import { inspectorEn } from "./inspector.en";

/**
 * Interface text of the `form-designer` web feature (PG-029 Form Designer and its dialogs). English is the catalog source (Phase
 * C14 §3.1); `fr.ts` has exactly these keys and placeholders. The catalog is split by area so it stays readable:
 * `designer.*` (designer page, add/edit field, grid, sections, version behaviour, registration, form permissions) and
 * `inspector.*` (inspector, field security, rules, options, option lists, field configuration, comparison and publish review).
 * The area key prefixes are disjoint (a test checks it). Text of the `packages/form-designer` package is in that package.
 */
const renameEn = {
  "designer.rename.title": "Rename form",
  "designer.rename.description": "Changes the name shown everywhere in the application. Published versions, records, permissions, sharing and history are unchanged, and no new version is created. The change is audited.",
  "designer.rename.cancel": "Cancel",
  "designer.rename.save": "Save name",
  "designer.rename.currentName": "Current name:",
  "designer.rename.newName": "New name",
  "designer.rename.help": "Up to {maxLength} characters. Names do not need to be unique.",
  "designer.rename.problemEmpty": "Enter a form name.",
  "designer.rename.problemTooLong": "Use at most {maxLength} characters.",
  "designer.rename.problemControl": "Remove line breaks, tabs and other control characters.",
} as const satisfies Catalog;

export const en = { ...renameEn, ...designerEn, ...inspectorEn } as const satisfies Catalog;

export { renameEn };
