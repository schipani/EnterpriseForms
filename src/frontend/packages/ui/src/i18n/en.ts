import type { Catalog } from "@enterpriseforms/i18n";

/**
 * Interface text of the shared catalogue controls of `packages/ui` (Phase C14b WP-0 §3.11): the catalogue option picker, its
 * groups and paging, and the read-only presentation of a stored value that is no longer available. Availability status names
 * themselves come from the shared presentation catalogue (`presentation.availability.*`).
 */
export const en = {
  "uiCatalogue.picker.unavailableGroup": "No longer available",
  "uiCatalogue.picker.organizationDefault": "Organization default",
  "uiCatalogue.picker.loadMore": "Show more choices",
  "uiCatalogue.picker.loadingMore": "Loading more choices",
  "uiCatalogue.picker.loaded": { one: "{count} choice loaded; more are available.", other: "{count} choices loaded; more are available." },
  "uiCatalogue.picker.historicalOption": "{label} ({status})",
  "uiCatalogue.instruction.DisabledByOrganization": "Your organization has disabled this choice. The saved value is kept; choose an available option before saving changes.",
  "uiCatalogue.instruction.DeactivatedByDesigner": "This choice is no longer available. The saved value is kept; choose an available option before saving changes.",
  "uiCatalogue.instruction.IncompatibleWithParent": "This choice does not fit the selected parent value. The saved value is kept; choose a compatible option before saving changes.",
  "uiCatalogue.number.ambiguous": "This number could be read as two different numbers. Write it without a thousands separator, or with another digit after the decimal separator.",
  "uiCatalogue.number.invalid": "Write a number such as {example}.",
} as const satisfies Catalog;
