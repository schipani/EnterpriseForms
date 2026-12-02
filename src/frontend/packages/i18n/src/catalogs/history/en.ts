import type { Catalog } from "../../catalog";

/**
 * Record history text (Phase C14 §3.3). `history.changeKind.<Kind>` renders the server's `changeKind` code of a version row; a
 * kind that carries parameters also has `.withParameters` (e.g. `Restored` with `restoredFromVersion`). Never derived from English.
 */
export const en = {
  "history.changeKind.Created": "Created",
  "history.changeKind.ProtectionUpdated": "Protection update (system)",
  "history.changeKind.Edited": "Edited",
  "history.changeKind.SharedEdited": "Shared fields edited",
  "history.changeKind.Submitted": "Submitted",
  "history.changeKind.Reopened": "Reopened",
  "history.changeKind.Archived": "Archived",
  "history.changeKind.Unarchived": "Unarchived",
  "history.changeKind.DocumentAdded": "Document added",
  "history.changeKind.DocumentRemoved": "Document removed",
  "history.changeKind.Restored": "Restored an earlier version",
  "history.changeKind.Restored.withParameters": "Restored version {restoredFromVersion}",
  "history.actorName.Directory": "The user's directory display name (user content, shown as given)",
  "history.actorName.UnknownUser": "Unknown user",
  "history.actorName.ProtectionMigrationSystem": "System (field protection update)",
} as const satisfies Catalog;
