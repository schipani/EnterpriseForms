import type { HelpArea } from "../../types";

export const records: HelpArea = {
  id: "records",
  heading: "Fiches",
  order: 2,
  release: "2026.12",
  articles: [
    {
      id: "create-edit-record",
      heading: "Créer et modifier une fiche",
      summary: "Saisissez de l'information avec un formulaire publié, enregistrez-la et revenez la modifier.",
      purpose: "Une fiche est un formulaire rempli. Elle garde son propre historique et son propre propriétaire, quelle que soit la version du formulaire publiée par la suite.",
      prerequisites: ["Vous pouvez utiliser le formulaire, et celui-ci a une version publiée.", "Pour modifier, vous devez être propriétaire de la fiche ou avoir reçu l'autorisation de modifier les parties voulues."],
      dependencies: ["Les règles du formulaire déterminent quels champs sont affichés ou obligatoires.", "Les documents et les fiches liées s'ajoutent depuis la fiche elle-même."],
      steps: ["Ouvrez Formulaires, choisissez le formulaire et commencez une nouvelle fiche, ou ouvrez la fiche depuis Mes fiches et choisissez Modifier.", "Remplissez les champs. Vous devez remplir les champs obligatoires avant de pouvoir soumettre la fiche.", "Choisissez Enregistrer. La fiche est vérifiée de nouveau après l'enregistrement."],
      outcomes: ["Vous devenez propriétaire de la fiche que vous créez.", "Chaque modification enregistrée s'ajoute à l'historique de la fiche."],
      guidance: ["Pour corriger une valeur, modifiez la fiche. Pour revenir à ce qu'elle disait auparavant, utilisez plutôt son historique."],
      refusals: ["L'enregistrement ou la soumission est refusé lorsqu'une valeur n'est pas valide, ou qu'un champ obligatoire est vide à la soumission. Les champs à corriger sont indiqués.", "Si quelqu'un d'autre a enregistré la fiche pendant que vous la modifiiez, votre enregistrement est refusé afin de ne pas écraser sa modification. Vous pouvez appliquer de nouveau vos changements à la dernière version.", "Si votre accès change pendant la modification, vos changements ne sont pas enregistrés et sont effacés de la page.", "Si une fiche est partagée avec vous en partie seulement, vous ne pouvez voir et modifier que les parties partagées avec vous."],
      keywords: ["nouvelle fiche", "enregistrer", "mes fiches", "modifier"],
    },
    {
      id: "record-lifecycle-history",
      heading: "Soumettre, archiver et consulter l'historique d'une fiche",
      summary: "Verrouillez une fiche terminée, archivez-la, puis consultez ou restaurez ses versions antérieures.",
      purpose: "Une fiche passe de l'état Brouillon à l'état Soumise et peut être archivée. Son historique énumère chaque version enregistrée, ce qui permet de voir ce qui a changé et qui l'a changé.",
      prerequisites: ["Vous devez être propriétaire de la fiche pour la soumettre, l'archiver, la désarchiver ou la rouvrir."],
      dependencies: ["Une fiche soumise ou archivée est en lecture seule pour tout le monde.", "L'historique n'affiche que ce que vous avez le droit de voir."],
      steps: ["Pour terminer une fiche, choisissez Soumettre. Pour la mettre de côté, choisissez Archiver.", "Pour la modifier de nouveau, rouvrez la fiche soumise en indiquant une raison, ou désarchivez la fiche archivée.", "Ouvrez Historique pour voir les versions enregistrées. Ouvrez une version pour la consulter ; tant que la fiche est un brouillon, choisissez Restaurer cette version pour voir ce qui la distingue de la fiche actuelle et la restaurer."],
      outcomes: ["La restauration crée une nouvelle version avec les valeurs antérieures. Toutes les versions précédentes, y compris celle que vous avez remplacée, restent dans l'historique."],
      guidance: ["Soumettez lorsqu'aucune autre modification n'est prévue. Archivez lorsque la fiche doit quitter votre liste de travail tout en étant conservée."],
      refusals: ["Une fiche soumise ou archivée ne peut pas être modifiée. Rouvrez-la ou désarchivez-la d'abord.", "Une version qui ne peut pas être vérifiée n'est pas affichée et ne peut pas être restaurée. La fiche est alors mise en attente d'examen.", "Une version ne peut pas être restaurée si ses valeurs ne respecteraient plus les règles du formulaire actuel."],
      keywords: ["soumettre", "archiver", "rouvrir", "désarchiver", "historique", "restaurer une version"],
    },
  ],
};
