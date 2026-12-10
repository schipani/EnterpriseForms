import type { Translation } from "@enterpriseforms/i18n";
import type { en } from "./en";

/** BL-DOCSEC-01 DS-2b: Designer document security settings text. */
export const fr = {
  "designerDocSec.settings.title": "Sécurité des documents",
  "designerDocSec.settings.intro": "Les niveaux de sécurité que les personnes peuvent choisir en téléversant un document dans ce champ. La politique de l'organisation s'applique toujours et ne peut pas être affaiblie ici.",
  "designerDocSec.settings.permitted": "Niveaux permis",
  "designerDocSec.level.Secured": "Sécurisé",
  "designerDocSec.level.Protected": "Protégé",
  "designerDocSec.levelHelp.Secured": "Chiffré. Toute personne ayant accès à la fiche peut l'ouvrir.",
  "designerDocSec.levelHelp.Protected": "Chiffré et verrouillé par un NIP que chaque personne saisit pour l'ouvrir.",
  "designerDocSec.settings.protectedUnavailable": "Non offert : l'organisation n'offre pas les documents protégés pour le moment.",
  "designerDocSec.settings.minimum": "Niveau minimal",
  "designerDocSec.settings.minimumHelp": "Aucun document ne peut être téléversé sous ce niveau.",
  "designerDocSec.settings.default": "Niveau par défaut",
  "designerDocSec.settings.defaultHelp": "Présélectionné lors d'un téléversement. Les personnes peuvent choisir un autre niveau permis.",
  "designerDocSec.settings.looseningNote": "Permettre un niveau inférieur ou abaisser le minimum exige une nouvelle confirmation à la publication.",
  "designerDocSec.settings.existingNote": "Les documents déjà téléversés gardent leur niveau.",
} as const satisfies Translation<typeof en>;
