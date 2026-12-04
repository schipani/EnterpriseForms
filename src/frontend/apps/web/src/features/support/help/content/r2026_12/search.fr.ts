import type { HelpArea } from "../../types";

export const search: HelpArea = {
  id: "search",
  heading: "Recherche",
  order: 5,
  release: "2026.12",
  articles: [
    {
      id: "find-records",
      heading: "Trouver une fiche",
      summary: "Utilisez Mes fiches et ses filtres pour trouver les fiches dont vous êtes propriétaire ou que l'on a partagées avec vous.",
      purpose: "Mes fiches énumère les fiches que vous pouvez voir. Vous pouvez restreindre la liste par formulaire et par état, ou chercher une fiche au moyen de sa référence.",
      prerequisites: ["Vous avez accès à au moins une fiche."],
      dependencies: ["La liste n'affiche jamais les fiches auxquelles vous n'avez pas accès, et une fiche partagée en partie n'affiche que ce que vous avez le droit de voir."],
      steps: ["Ouvrez Mes fiches.", "Choisissez un filtre de formulaire ou d'état.", "Saisissez une référence ou un identifiant de fiche pour aller directement à une fiche."],
      outcomes: ["Seules les fiches que vous pouvez voir sont énumérées."],
      guidance: ["Si vous ne trouvez pas une fiche attendue, demandez à son propriétaire de la partager avec vous."],
      refusals: ["Une fiche à laquelle vous n'avez pas accès est traitée comme introuvable, afin de ne pas révéler son existence."],
      keywords: ["mes fiches", "filtre", "référence", "liste"],
    },
    {
      id: "advanced-search",
      heading: "Recherche avancée et ce qui peut être recherché",
      summary: "Cherchez dans les fiches d'un formulaire selon des champs approuvés, et comprenez pourquoi les champs protégés ne peuvent pas être recherchés.",
      purpose: "La recherche avancée trouve les fiches d'un formulaire dont les champs approuvés répondent à toutes vos conditions.",
      prerequisites: ["Vous pouvez rechercher dans les champs du formulaire. Les champs qui peuvent l'être sont approuvés un à un par les administrateurs de la sécurité de votre organisation."],
      dependencies: ["Les champs protégés sont chiffrés pour la confidentialité et ne peuvent pas faire l'objet d'une recherche. Le texte libre et les documents ne peuvent donc pas, par défaut, faire l'objet d'une recherche.", "Votre propre accès limite chaque résultat."],
      steps: ["Dans Mes fiches, choisissez le formulaire.", "Ouvrez la recherche avancée et ajoutez une condition en choisissant un champ, une condition et une valeur.", "Ajoutez d'autres conditions au besoin. Toutes doivent être satisfaites.", "Choisissez Rechercher des fiches."],
      outcomes: ["Vous voyez les fiches correspondantes auxquelles vous avez accès, ou un message clair indiquant que la recherche n'a pas pu être menée à terme."],
      guidance: ["Renseignez-vous sur les champs approuvés par votre organisation ; la recherche avancée les énumère."],
      refusals: ["Une recherche dont l'exhaustivité ne peut pas être vérifiée n'est jamais présentée comme une liste partielle. Vous voyez une explication, et une liste vide signifie toujours qu'aucune fiche ne correspond.", "Une recherche qui donnerait plus de fiches qu'une recherche ne peut en afficher vous demande de la restreindre.", "La recherche avancée peut être désactivée dans votre organisation tant qu'elle ne peut pas donner de réponses complètes."],
      keywords: ["avancée", "conditions", "chiffré", "non interrogeable", "champs approuvés"],
    },
  ],
};
