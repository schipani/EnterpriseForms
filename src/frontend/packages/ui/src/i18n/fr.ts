import type { Translation } from "@enterpriseforms/i18n";
import type { en } from "./en";

/** Canadian French interface text of the shared controls of `packages/ui` (Phase C14b; UX modernization P0). Claude-drafted; AI-reviewed with automated checks (C-233), not human-certified. */
export const fr = {
  "uiCatalogue.picker.unavailableGroup": "Options qui ne sont plus disponibles",
  "uiCatalogue.picker.organizationDefault": "Valeur par défaut de l'organisation",
  "uiCatalogue.picker.loadMore": "Afficher plus d'options",
  "uiCatalogue.picker.loadingMore": "Chargement d'autres options",
  "uiCatalogue.picker.loaded": { one: "{count} option chargée ; d'autres sont disponibles.", other: "{count} options chargées ; d'autres sont disponibles." },
  "uiCatalogue.instruction.DisabledByOrganization": "Votre organisation a désactivé cette option. La valeur enregistrée est conservée ; choisissez une option disponible avant d'enregistrer des modifications.",
  "uiCatalogue.instruction.DeactivatedByDesigner": "Cette option n'est plus disponible. La valeur enregistrée est conservée ; choisissez une option disponible avant d'enregistrer des modifications.",
  "uiCatalogue.instruction.IncompatibleWithParent": "Cette option ne correspond pas à la valeur parente sélectionnée. La valeur enregistrée est conservée ; choisissez une option compatible avant d'enregistrer des modifications.",
  "uiShared.pageHeader.actions": "Actions de la page",
  "uiShared.pageHeader.moreActions": "Autres actions",
  "uiShared.pageHeader.breadcrumb": "Fil d'Ariane",
  "uiShared.sidePanel.close": "Fermer le panneau",
  "uiShared.sidePanel.collapse": "Réduire le panneau",
  "uiShared.sidePanel.expand": "Agrandir le panneau",
  "uiShared.sidePanel.resize": "Redimensionner le panneau",
  "uiShared.sidePanel.resizeHint": "Utilisez les flèches gauche et droite pour modifier la largeur.",
  "uiShared.sidePanel.dirtyTitle": "Abandonner les modifications non enregistrées ?",
  "uiShared.sidePanel.dirtyBody": "Les modifications apportées dans ce panneau n'ont pas été enregistrées.",
  "uiShared.sidePanel.discard": "Abandonner les modifications",
  "uiShared.sidePanel.keepEditing": "Poursuivre la modification",
  "uiShared.button.busy": "Traitement en cours",
  "uiShared.toast.region": "Avis",
  "uiShared.toast.dismiss": "Fermer l'avis",
  "uiShared.stepper.label": "Progression",
  "uiShared.stepper.step": "Étape {number} sur {total}",
  "uiShared.stepper.completed": "terminée",
  "uiShared.stepper.current": "étape en cours",
  "uiShared.menu.destructive": "Action destructive",
} as const satisfies Translation<typeof en>;
