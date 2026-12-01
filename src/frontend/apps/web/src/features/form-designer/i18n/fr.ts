import type { Translation } from "@enterpriseforms/i18n";
import { designerFr } from "./designer.fr";
import type { en } from "./en";
import { inspectorFr } from "./inspector.fr";

/**
 * Canadian French text of the `form-designer` web feature. Claude-drafted Development/Test text following
 * `packages/i18n/GLOSSARY.md`; a human Canadian French language review is required before production use (C19).
 */
const renameFr = {
  "designer.rename.title": "Renommer le formulaire",
  "designer.rename.description": "Modifie le nom affiché partout dans l'application. Les versions publiées, les fiches, les autorisations, les partages et l'historique sont inchangés, et aucune nouvelle version n'est créée. La modification est auditée.",
  "designer.rename.cancel": "Annuler",
  "designer.rename.save": "Enregistrer le nom",
  "designer.rename.currentName": "Nom actuel :",
  "designer.rename.newName": "Nouveau nom",
  "designer.rename.help": "Jusqu'à {maxLength} caractères. Les noms n'ont pas à être uniques.",
  "designer.rename.problemEmpty": "Entrez un nom de formulaire.",
  "designer.rename.problemTooLong": "Utilisez au plus {maxLength} caractères.",
  "designer.rename.problemControl": "Retirez les sauts de ligne, les tabulations et les autres caractères de contrôle.",
} as const;

export const fr = { ...renameFr, ...designerFr, ...inspectorFr } as const satisfies Translation<typeof en>;
