import type { Catalog } from "@enterpriseforms/i18n";

/**
 * Interface text of the `related-forms` feature (PG-018 child record lists, new child record). English is the catalog source
 * (Phase C14 §3.1). List labels, relationship names, child form names and summary values are data, never catalog text; where a
 * message names the child form, `{name}` is replaced by the bidi-isolated form name element.
 */
export const en = {
  "relatedForms.list.title": "{label} ({count})",
  "relatedForms.list.refresh": "Refresh",
  "relatedForms.list.add": "Add {name}",
  "relatedForms.list.loading": "Loading {label}",
  "relatedForms.list.empty": "No {name} records yet.",
  "relatedForms.list.unnamedItem": "({name} {position})",
  "relatedForms.column.position": "#",
  "relatedForms.column.status": "Status",
  "relatedForms.column.integrity": "Integrity",
  "relatedForms.column.actions": "Actions",
  "relatedForms.integrity.Verified": "Verified",
  "relatedForms.integrity.Unverified": "Unverified",
  "relatedForms.integrity.Quarantined": "Quarantined",
  "relatedForms.integrity.Failed": "Failed",
  "relatedForms.actions.more": "More actions for record {position}",
  "relatedForms.actions.edit": "Edit",
  "relatedForms.actions.view": "View",
  "relatedForms.actions.remove": "Remove from list",
  "relatedForms.unlink.title": "Remove this {name} from the list",
  "relatedForms.unlink.description": "The child record and its history are kept; only the link to this parent is ended through the authority.",
  "relatedForms.unlink.cancel": "Cancel",
  "relatedForms.unlink.confirm": "Remove from list",
  "relatedForms.unlink.reason": "Reason",
  "relatedForms.newChild.loading": "Loading",
  "relatedForms.newChild.unknownRelationship": "Unknown relationship",
  "relatedForms.newChild.noVersion": "The child form has no published version",
  "relatedForms.newChild.layoutError": "Child layout could not be parsed",
  "relatedForms.newChild.title": "Add {name}",
  "relatedForms.newChild.lead": "{relationship} on {parent}",
  "relatedForms.newChild.submit": "Add {name}",
  "relatedForms.newChild.cancel": "Cancel",
} as const satisfies Catalog;
