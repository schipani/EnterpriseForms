import type { Translation } from "@enterpriseforms/i18n";
import type { en } from "./en";

/**
 * Canadian French text of the `form-catalog` feature. Claude-drafted Development/Test text following
 * `packages/i18n/GLOSSARY.md`; it is AI-reviewed with automated checks (C-233), not human-certified.
 */
export const fr = {
  "formCatalog.list.title": "Formulaires",
  "formCatalog.list.lead": "Les modèles sont conçus et publiés ici ; les fiches sont créées à partir d'une version publiée.",
  "formCatalog.list.refresh": "Actualiser",
  "formCatalog.list.newForm": "Nouveau formulaire",
  "formCatalog.list.loading": "Chargement des formulaires",
  "formCatalog.list.caption": "Définitions de formulaires",
  "formCatalog.list.empty": "Aucun formulaire ne vous est visible.",
  "formCatalog.column.form": "Formulaire",
  "formCatalog.column.published": "Publié",
  "formCatalog.column.draft": "Brouillon",
  "formCatalog.column.modified": "Modifié",
  "formCatalog.column.actions": "Actions",
  "formCatalog.status.notPublished": "Non publié",
  "formCatalog.status.publishedVersion": "v{version}",
  "formCatalog.status.draftPending": "Brouillon en attente",
  "formCatalog.status.noDraft": "Aucun",
  "formCatalog.actions.more": "Autres actions pour {name}",
  "formCatalog.actions.design": "Concevoir",
  "formCatalog.actions.newRecord": "Nouvelle fiche",
  "formCatalog.actions.rename": "Renommer",
  "formCatalog.actions.records": "Fiches utilisant ce formulaire",
  "formCatalog.renamed.title": "Formulaire renommé",
  "formCatalog.renamed.dismiss": "Fermer",
  "formCatalog.renamed.bodyBefore": "Nouveau nom du formulaire : « ",
  "formCatalog.renamed.bodyAfter": " ». Ses versions, ses fiches et ses autorisations sont inchangées.",
  // Phase C16 (OD-AI-7) : formulaires archivés.
  "formCatalog.list.showArchived": "Afficher les formulaires archivés",
  "formCatalog.list.showArchivedHelp": "Les formulaires archivés ne reçoivent aucune nouvelle fiche. Seuls les formulaires que vous pouvez concevoir sont affichés.",
  "formCatalog.status.archived": "Archivé",
  "formCatalog.actions.archive": "Archiver",
  "formCatalog.actions.unarchive": "Désarchiver",
  "formCatalog.archived.title": "Formulaire archivé",
  "formCatalog.archived.body": "Aucune nouvelle fiche ne peut être créée à partir de celui-ci. Les fiches existantes ne changent pas.",
  "formCatalog.unarchived.title": "Formulaire désarchivé",
  "formCatalog.unarchived.body": "Des fiches peuvent de nouveau être créées à partir de celui-ci.",

  "formCatalog.new.title": "Nouveau formulaire",
  "formCatalog.new.lead": "Créez le modèle, puis ajoutez des champs et publiez une version avant de pouvoir créer des fiches.",
  "formCatalog.new.name": "Nom du formulaire",
  "formCatalog.new.description": "Description",
  "formCatalog.new.sourceLanguage": "Langue du formulaire",
  "formCatalog.new.sourceLanguageHelp": "La langue dans laquelle le nom, les libellés et le texte d'aide du formulaire sont rédigés. Des traductions dans d'autres langues pourront être ajoutées plus tard ; les valeurs enregistrées ne sont jamais traduites.",
  "formCatalog.new.usersLegend": "Qui peut créer des fiches avec ce formulaire",
  "formCatalog.new.usersHelp": "Concevoir un formulaire ne donne jamais accès à ses fiches ; l'accès aux fiches dépend de la propriété et des partages explicites.",
  "formCatalog.new.loadingUsers": "Chargement des utilisateurs",
  "formCatalog.new.create": "Créer le formulaire",
  "formCatalog.new.cancel": "Annuler",
} as const satisfies Translation<typeof en>;
