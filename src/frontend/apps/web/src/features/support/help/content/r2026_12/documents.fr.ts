import type { HelpArea } from "../../types";

export const documents: HelpArea = {
  id: "documents",
  heading: "Documents",
  order: 4,
  release: "2026.12",
  articles: [
    {
      id: "upload-documents",
      heading: "Téléverser des documents dans une fiche",
      summary: "Ajoutez des fichiers à une fiche et comprenez pourquoi un fichier n'est pas encore disponible.",
      purpose: "Les documents sont joints à une fiche au moyen d'un champ de documents. Chaque fichier est vérifié avant que quiconque puisse l'ouvrir.",
      prerequisites: ["Vous pouvez modifier la partie de la fiche qui contient les documents.", "Le fichier doit respecter les limites indiquées avec le champ, soit le nombre de fichiers, la taille et les types permis."],
      dependencies: ["Les fichiers sont soumis à une analyse antimaliciel et stockés de façon protégée avant de devenir disponibles.", "Un téléversement se poursuit pendant que vous naviguez dans l'application. La fermeture de tous les onglets de l'application peut l'interrompre, et vous devrez alors choisir de nouveau le fichier."],
      steps: ["Ouvrez la fiche et allez au champ de documents.", "Déposez les fichiers sur le champ ou choisissez Choisir des fichiers.", "Suivez la progression dans la liste ou dans le Centre de téléversement. Vous pouvez suspendre, reprendre, réessayer ou annuler un fichier.", "Attendez que l'état indique Prêt."],
      outcomes: ["Un document prêt peut être consulté et téléchargé par les personnes qui y ont accès."],
      guidance: ["Téléversez les gros fichiers avec une connexion stable et gardez l'application ouverte jusqu'à ce qu'ils soient prêts. Si un téléversement s'arrête, utilisez Reprendre ou Réessayer."],
      refusals: ["Un fichier trop volumineux, d'un type non permis ou au-delà du nombre maximal de fichiers n'est pas ajouté. La raison est affichée avec le nom du fichier.", "Un fichier que l'analyse juge dangereux est rejeté et ne peut pas être ouvert.", "Un document en cours de traitement ne peut pas encore être téléchargé."],
      keywords: ["fichier", "pièce jointe", "analyse", "en attente", "quarantaine", "reprendre", "upload"],
    },
    {
      id: "manage-documents",
      heading: "Télécharger, remplacer et retirer des documents",
      summary: "Travaillez avec les documents déjà présents dans une fiche et consultez leurs versions antérieures.",
      purpose: "Les documents conservent leurs versions : remplacer ou retirer un document ne détruit jamais ce qui existait avant.",
      prerequisites: ["Pour télécharger, vous pouvez lire le document. Pour remplacer ou retirer, vous pouvez modifier les documents de la fiche."],
      dependencies: ["Le partage d'une fiche ne partage les documents que s'ils ont été choisis dans le partage."],
      steps: ["Ouvrez les documents de la fiche et choisissez Télécharger.", "Choisissez Remplacer et sélectionnez le nouveau fichier. Il devient la version actuelle dès qu'il est prêt.", "Choisissez Versions pour consulter ou télécharger une version antérieure.", "Choisissez Retirer, saisissez une raison et confirmez."],
      outcomes: ["Un document supprimé en vertu de la politique de conservation de l'organisation apparaît comme supprimé dans les versions antérieures qui le contenaient.", "Un document retiré est dissocié de la fiche, et ses versions sont conservées pour l'audit et la récupération."],
      guidance: ["Remplacez un document lorsqu'il s'agit du même document mis à jour. Retirez-le lorsqu'il ne doit plus faire partie de la fiche."],
      refusals: ["Un document qui n'est pas prêt, ou dont l'intégrité n'a pas pu être confirmée, n'est pas offert au téléchargement.", "Une personne qui reçoit un partage délégué peut consulter et télécharger, mais pas remplacer."],
      keywords: ["versions", "remplacer", "retirer", "télécharger"],
    },
  ],
};
