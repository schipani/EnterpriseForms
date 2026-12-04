import type { HelpArea } from "../../types";

export const security: HelpArea = {
  id: "security",
  heading: "Opérations de sécurité",
  order: 7,
  release: "2026.12",
  articles: [
    {
      id: "security-home",
      heading: "Accueil sécurité et incidents",
      summary: "Pour les administrateurs de la sécurité et les auditeurs. Voyez l'état de la sécurité de votre organisation et assurez le suivi des incidents.",
      purpose: "L'accueil sécurité indique si la protection fonctionne, soit les décisions d'accès, les changements de sécurité encore en cours d'application, la transmission des événements d'audit et la part de l'information stockée qui est chiffrée.",
      prerequisites: ["Vous êtes administrateur de la sécurité ou vous avez l'autorisation de consulter l'audit."],
      dependencies: ["Il n'affiche que l'état de votre organisation.", "Les incidents sont des problèmes que l'application a constatés en traitant les demandes, par exemple une fiche dont la vérification a échoué."],
      steps: ["Ouvrez Accueil sécurité depuis le menu principal.", "Administrateurs de la sécurité : ouvrez Incidents de sécurité pour voir chaque incident, son historique et ses notes.", "Ajoutez des notes d'enquête et expliquez la résolution avant de fermer un incident."],
      outcomes: ["Chaque incident conserve son historique et le nom de la personne qui l'a traité."],
      guidance: ["Regardez d'abord tout ce qui est marqué comme non résolu."],
      refusals: ["Les pages et les actions ne sont montrées qu'aux rôles qui en ont besoin. Ouvrir l'une d'elles sans le rôle affiche un avis indiquant que vous n'y êtes pas autorisé.", "Un incident ne peut pas être fermé sans note de résolution."],
      keywords: ["incident", "administrateur de la sécurité", "surveillance", "couverture du chiffrement"],
    },
    {
      id: "audit-activity",
      heading: "Mon activité et l'explorateur d'audit",
      summary: "Consultez vos propres actions récentes et examinez ce qui a été consigné dans votre organisation.",
      purpose: "L'activité montre qui a fait quoi et quand. Elle vous aide à vérifier votre propre travail et aide les auditeurs à examiner les changements.",
      prerequisites: ["Tout le monde peut voir Mon activité. L'explorateur d'audit et la chronologie des commandes de sécurité exigent l'autorisation de consulter l'audit."],
      dependencies: ["Les valeurs sensibles ne sont pas affichées dans le journal d'audit. Certains détails ne sont pas affichés en vertu de la politique.", "Les heures sont affichées dans votre fuseau horaire."],
      steps: ["Ouvrez Mon activité depuis le menu principal.", "Les auditeurs ouvrent Audit et filtrent par personne, action, fiche ou date, puis ouvrent un événement pour en voir le détail."],
      outcomes: ["Les événements apparaissent dans l'ordre où ils se sont produits."],
      guidance: ["Commencez par une plage de dates et une action, car les recherches larges donnent beaucoup de résultats."],
      refusals: ["Les événements extérieurs à votre organisation, ou portant sur des fiches que vous ne pouvez pas voir, ne sont pas affichés.", "Un événement qui n'a pas pu être vérifié de façon indépendante est signalé comme tel plutôt que masqué."],
      keywords: ["audit", "journal d'audit", "activité", "chronologie", "événements"],
    },
  ],
};
