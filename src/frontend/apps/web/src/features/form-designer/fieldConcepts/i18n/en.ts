import type { Catalog } from "@enterpriseforms/i18n";

/** Interface text of the field-concept link in Edit field (Phase C16, CLAUDE.md §2.2). English is the source. */
export const en = {
  "designer.fieldConcept.heading": "Search concept",
  "designer.fieldConcept.intro": "Link this field to an organization concept, such as Email address, so that search across forms finds the same meaning in different forms. The field takes part in search only after a Security Administrator approves it for search.",
  "designer.fieldConcept.protectedTitle": "Protected fields cannot be linked to a concept",
  "designer.fieldConcept.protectedBody": "Only Public or Internal fields stored without application encryption can be linked. Confidential, Restricted and encrypted fields are never searchable.",
  "designer.fieldConcept.loading": "Loading the organization concepts",
  "designer.fieldConcept.label": "Linked concept",
  "designer.fieldConcept.none": "No concept",
  "designer.fieldConcept.retiredChoice": "{concept} (retired)",
  "designer.fieldConcept.help": "Only concepts with the same data type as this field are listed. The change is saved at once and does not change the draft.",
  "designer.fieldConcept.saved": "Concept link saved.",
  "designer.fieldConcept.newConcept": "New concept",
  "designer.fieldConcept.newName": "Concept name",
  "designer.fieldConcept.newKey": "Concept key",
  "designer.fieldConcept.newKeyHelp": "Lower-case letters, digits and underscores, starting with a letter. The key never changes.",
  "designer.fieldConcept.newTypeNote": "The new concept takes this field's data type.",
  "designer.fieldConcept.createAndLink": "Create and link",
  "designer.fieldConcept.cancel": "Cancel",
} as const satisfies Catalog;
