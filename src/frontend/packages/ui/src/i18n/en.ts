import type { Catalog } from "@enterpriseforms/i18n";

/**
 * Interface text of the shared controls that live only in `packages/ui`: the catalogue option picker (Phase C14b WP-0 §3.11) and the
 * UX modernization P0 components (PageHeader, SidePanel, Toast, Stepper). Availability status names come from the shared presentation
 * catalogue (`presentation.availability.*`).
 */
export const en = {
  "uiCatalogue.picker.unavailableGroup": "No longer available",
  "uiCatalogue.picker.organizationDefault": "Organization default",
  "uiCatalogue.picker.loadMore": "Show more choices",
  "uiCatalogue.picker.loadingMore": "Loading more choices",
  "uiCatalogue.picker.loaded": { one: "{count} choice loaded; more are available.", other: "{count} choices loaded; more are available." },
  "uiCatalogue.instruction.DisabledByOrganization": "Your organization has disabled this choice. The saved value is kept; choose an available option before saving changes.",
  "uiCatalogue.instruction.DeactivatedByDesigner": "This choice is no longer available. The saved value is kept; choose an available option before saving changes.",
  "uiCatalogue.instruction.IncompatibleWithParent": "This choice does not fit the selected parent value. The saved value is kept; choose a compatible option before saving changes.",
  "uiShared.pageHeader.actions": "Page actions",
  "uiShared.pageHeader.moreActions": "More actions",
  "uiShared.pageHeader.breadcrumb": "Breadcrumb",
  "uiShared.sidePanel.close": "Close panel",
  "uiShared.sidePanel.collapse": "Collapse panel",
  "uiShared.sidePanel.expand": "Expand panel",
  "uiShared.sidePanel.resize": "Resize panel",
  "uiShared.sidePanel.resizeHint": "Use the left and right arrow keys to change the width.",
  "uiShared.sidePanel.dirtyTitle": "Discard unsaved changes?",
  "uiShared.sidePanel.dirtyBody": "The changes made in this panel have not been saved.",
  "uiShared.sidePanel.discard": "Discard changes",
  "uiShared.sidePanel.keepEditing": "Keep editing",
  "uiShared.button.busy": "Working",
  "uiShared.toast.region": "Notifications",
  "uiShared.toast.dismiss": "Dismiss notification",
  "uiShared.stepper.label": "Progress",
  "uiShared.stepper.step": "Step {number} of {total}",
  "uiShared.stepper.completed": "completed",
  "uiShared.stepper.current": "current step",
  "uiShared.menu.destructive": "Destructive action",
} as const satisfies Catalog;
