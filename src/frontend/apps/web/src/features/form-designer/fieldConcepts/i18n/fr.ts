import type { Translation } from "@enterpriseforms/i18n";
import type { en } from "./en";

/** French interface text of the field-concept link. Status: Claude-drafted Development/Test text, AI-reviewed with automated checks (C-233), not human-certified. */
export const fr = {
  "designer.fieldConcept.heading": "Concept de recherche",
  "designer.fieldConcept.intro": "Liez ce champ à un concept de l'organisation, comme Adresse courriel, pour que la recherche dans tous les formulaires trouve le même sens dans des formulaires différents. Le champ ne participe à la recherche qu'une fois approuvé pour la recherche par un administrateur de la sécurité.",
  "designer.fieldConcept.protectedTitle": "Les champs protégés ne peuvent pas être liés à un concept",
  "designer.fieldConcept.protectedBody": "Seuls les champs publics ou internes stockés sans chiffrement applicatif peuvent être liés. Les champs confidentiels, restreints et chiffrés ne sont jamais consultables par recherche.",
  "designer.fieldConcept.loading": "Chargement des concepts de l'organisation",
  "designer.fieldConcept.label": "Concept lié",
  "designer.fieldConcept.none": "Aucun concept",
  "designer.fieldConcept.retiredChoice": "{concept} (retiré)",
  "designer.fieldConcept.help": "Seuls les concepts du même type de données que ce champ sont affichés. La modification est enregistrée immédiatement et ne change pas le brouillon.",
  "designer.fieldConcept.saved": "Lien avec le concept enregistré.",
  "designer.fieldConcept.newConcept": "Nouveau concept",
  "designer.fieldConcept.newName": "Nom du concept",
  "designer.fieldConcept.newKey": "Clé du concept",
  "designer.fieldConcept.newKeyHelp": "Lettres minuscules, chiffres et traits de soulignement, en commençant par une lettre. La clé ne change jamais.",
  "designer.fieldConcept.newTypeNote": "Le nouveau concept prend le type de données de ce champ.",
  "designer.fieldConcept.createAndLink": "Créer et lier",
  "designer.fieldConcept.cancel": "Annuler",
} as const satisfies Translation<typeof en>;
