import type { Translation } from "@enterpriseforms/i18n";
import type { en } from "./en";

/** Canadian French text of nested repeating sections and cross-section moves. Claude-drafted, AI-reviewed with automated checks (C-233), not human-certified. */
export const fr = {
  "designerNesting.inspector.nestIn": "Se répète dans",
  "designerNesting.inspector.nestNone": "Chaque fiche (non imbriquée)",
  "designerNesting.inspector.nestEach": "Chaque entrée de {name}",
  "designerNesting.inspector.nestHelp": "Une section imbriquée se répète dans chaque entrée de la section choisie (au plus {depth} niveaux). Ce choix est permanent une fois que la section autorise plusieurs entrées.",
  "designerNesting.inspector.nestedIn": "Se répète dans chaque entrée de {name}. Ce choix ne peut pas être modifié.",
  "designerNesting.notice.fieldScopeChanged": "{name} a été déplacé dans {section}. Il n'avait aucune valeur enregistrée, donc rien d'autre n'a changé.",
} as const satisfies Translation<typeof en>;
