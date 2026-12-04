import type { Translation } from "@enterpriseforms/i18n";
import type { en } from "./en";

/**
 * Canadian French text of the `related-forms` feature. Claude-drafted Development/Test text following
 * `packages/i18n/GLOSSARY.md`; it is AI-reviewed with automated checks (C-233), not human-certified.
 */
export const fr = {
  "relatedForms.list.title": "{label} ({count})",
  "relatedForms.list.refresh": "Actualiser",
  "relatedForms.list.add": "Ajouter : {name}",
  "relatedForms.list.loading": "Chargement : {label}",
  "relatedForms.list.empty": "Aucune fiche pour l'instant ({name}).",
  "relatedForms.list.unnamedItem": "({name} {position})",
  "relatedForms.column.position": "No",
  "relatedForms.column.status": "État",
  "relatedForms.column.integrity": "Intégrité",
  "relatedForms.column.actions": "Actions",
  "relatedForms.integrity.Verified": "Vérifiée",
  "relatedForms.integrity.Unverified": "Non vérifiée",
  "relatedForms.integrity.Quarantined": "En quarantaine",
  "relatedForms.integrity.Failed": "Échec de la vérification",
  "relatedForms.actions.more": "Autres actions pour la fiche {position}",
  "relatedForms.actions.edit": "Modifier",
  "relatedForms.actions.view": "Afficher",
  "relatedForms.actions.remove": "Retirer de la liste",
  "relatedForms.unlink.title": "Retirer cette fiche de la liste ({name})",
  "relatedForms.unlink.description": "La fiche enfant et son historique sont conservés ; seul le lien avec cette fiche parente est supprimé par l'Autorité.",
  "relatedForms.unlink.cancel": "Annuler",
  "relatedForms.unlink.confirm": "Retirer de la liste",
  "relatedForms.unlink.reason": "Motif",
  "relatedForms.newChild.loading": "Chargement",
  "relatedForms.newChild.unknownRelationship": "Relation inconnue",
  "relatedForms.newChild.noVersion": "Le formulaire enfant n'a aucune version publiée",
  "relatedForms.newChild.layoutError": "La disposition du formulaire enfant n'a pas pu être lue",
  "relatedForms.newChild.title": "Ajouter : {name}",
  "relatedForms.newChild.lead": "{relationship} sur {parent}",
  "relatedForms.newChild.submit": "Ajouter : {name}",
  "relatedForms.newChild.cancel": "Annuler",

  // PG-018 liste complète des fiches associées (C16)
  "relatedForms.list.openFull": "Ouvrir la liste complète",
  "relatedForms.list.sortBy": "Trier par",
  "relatedForms.list.sortPosition": "Position",
  "relatedForms.list.paging": "Pages de la liste",
  "relatedForms.list.previous": "Page précédente",
  "relatedForms.list.next": "Page suivante",
  "relatedForms.list.pageOf": "Page {page} sur {pages}",
  "relatedForms.full.title": "Fiches associées",
  "relatedForms.full.lead": "Tous les éléments de cette liste, avec leur position, leur état et leur vérification d'intégrité.",
  "relatedForms.full.loading": "Chargement des fiches associées",
  "relatedForms.full.back": "Retour à la fiche",
  "relatedForms.full.unavailable": "Cette liste ne vous est pas accessible sur cette fiche.",
} as const satisfies Translation<typeof en>;
