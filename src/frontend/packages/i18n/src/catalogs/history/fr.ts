import type { Translation } from "../../catalog";
import type { en } from "./en";

/** Canadian French record history text. Claude-drafted Development/Test text (GLOSSARY.md); AI-reviewed with automated checks (C-233), not human-certified. */
export const fr = {
  "history.changeKind.Created": "Créée",
  "history.changeKind.ProtectionUpdated": "Mise à jour de la protection (système)",
  "history.changeKind.Edited": "Modifiée",
  "history.changeKind.SharedEdited": "Champs partagés modifiés",
  "history.changeKind.Submitted": "Soumise",
  "history.changeKind.Reopened": "Rouverte",
  "history.changeKind.Archived": "Archivée",
  "history.changeKind.Unarchived": "Désarchivée",
  "history.changeKind.DocumentAdded": "Document ajouté",
  "history.changeKind.DocumentRemoved": "Document retiré",
  "history.changeKind.Restored": "Version antérieure restaurée",
  "history.changeKind.Restored.withParameters": "Version {restoredFromVersion} restaurée",
  "history.actorName.Directory": "Nom affiché de l'utilisateur dans l'annuaire (contenu d'utilisateur, affiché tel quel)",
  "history.actorName.UnknownUser": "Utilisateur inconnu",
  "history.actorName.ProtectionMigrationSystem": "Système (mise à jour de la protection des champs)",
} as const satisfies Translation<typeof en>;
