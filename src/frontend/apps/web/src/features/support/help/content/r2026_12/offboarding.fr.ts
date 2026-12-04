import type { HelpArea } from "../../types";

export const offboarding: HelpArea = {
  id: "offboarding",
  heading: "Départ de l'organisation",
  order: 9,
  release: "2026.12",
  articles: [

    {
      id: "offboard-organization",
      heading: "Départ de l'organisation",
      summary: "Demandez la fermeture de l'organisation, suivez chaque étape, et sachez ce qui est conservé et pourquoi.",
      purpose: "Le départ ferme l'organisation sur la plateforme. Des opérateurs de la plateforme vérifient et approuvent chaque étape, et rien n'est supprimé sous suspension pour litige.",
      prerequisites: ["Seul un propriétaire de l'organisation peut demander le départ. On pourrait vous demander de confirmer de nouveau votre identité."],
      dependencies: ["Deux opérateurs de la plateforme doivent approuver la demande.", "Dès que les changements sont gelés, les fiches, les documents, les partages et les paramètres ne peuvent plus être modifiés.", "Avant la révocation de tous les accès, assurez-vous d'avoir reçu l'exportation complète de l'organisation."],
      steps: ["Ouvrez Organisation, puis Départ de l'organisation.", "Expliquez pourquoi l'organisation part et envoyez la demande.", "Suivez l'état et l'étape suivante attendue. Vous pouvez retirer la demande tant que les changements ne sont pas gelés.", "Une fois la fermeture terminée, affichez le reçu de clôture."],
      outcomes: ["L'organisation passe par la vérification, l'approbation, le gel, la confirmation de l'exportation, l'évaluation des suspensions pour litige, la révocation des accès et la disposition des données.", "Le reçu de clôture indique, pour chaque classe de données, ce qui a été supprimé, ce qui est prévu pour suppression et ce qui est conservé."],
      guidance: ["Retirez la demande si vous changez d'avis avant le gel. Après la révocation de tous les accès, vous pouvez encore lire l'état et, une fois la fermeture terminée, le reçu."],
      refusals: ["Les données sous suspension pour litige sont conservées, et non supprimées.", "Les preuves de sécurité sont toujours conservées.", "Les copies de sauvegarde du fournisseur restent en place jusqu'à leur expiration, et le reçu l'indique.", "Une demande qui nécessite un examen manuel est signalée comme telle plutôt que traitée en silence."],
      keywords: ["clôture", "départ", "reçu de clôture", "retirer la demande", "conservation"],
    },
  ],
};
